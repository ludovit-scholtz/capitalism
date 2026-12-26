using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>A merger refunds the absorbed company's offers once, even against a seller rejecting at the same moment.</summary>
    [Fact]
    public async Task AMerger_ReturnsTheMoneyHeldForBuildingOffers()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 934);
        var (merger, other) = (world.Players[1], world.Players[2]);
        var (absorbedId, outsideOfferId, ownOfferId, version) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        decimal before;

        Task<decimal> MergerCashAsync(AppDbContext db)
            => db.BankAccounts.Where(a => a.CompanyId == merger.CompanyId && a.CurrencyCode == world.CityCurrency).SumAsync(a => a.Balance);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var playerId = (await db.Companies.SingleAsync(c => c.Id == merger.CompanyId)).PlayerId;
            db.Companies.Add(new Company { Id = absorbedId, PlayerId = playerId, Name = "Absorbed" });
            db.Shareholdings.Add(new Shareholding { Id = Guid.NewGuid(), CompanyId = absorbedId, OwnerPlayerId = playerId, ShareCount = 10_000m });
            BuildingSaleOffer Offer(Guid id, Guid buildingId, Guid buyer, decimal amount) => new()
            {
                Id = id, BuildingId = buildingId, BuyerPlayerId = playerId, BuyerCompanyId = buyer, OfferVersion = version,
                OfferedPrice = amount, EscrowAmount = amount, EscrowCurrencyCode = world.CityCurrency,
            };
            // The absorbed company's offer on another player's building, and the successor's on the absorbed company's.
            var absorbedBuilding = await db.Buildings.SingleAsync(b => b.Id == merger.Buildings[0]);
            absorbedBuilding.CompanyId = absorbedId;
            db.BuildingSaleOffers.AddRange(
                Offer(outsideOfferId, other.Buildings[0], absorbedId, 300m), Offer(ownOfferId, absorbedBuilding.Id, merger.CompanyId, 200m));
            await db.SaveChangesAsync();
            before = await MergerCashAsync(db);
        }

        var merge = RunAsync(client, merger.Token,
            "mutation($input: MergeCompanyInput!) { mergeCompany(input: $input) { destinationCompanyId } }",
            new { input = new { targetCompanyId = absorbedId, destinationCompanyId = merger.CompanyId } });
        var reject = TestHelpers.ExecuteGraphQlAsync(client,
            "mutation($input: RejectBuildingOfferInput!) { rejectBuildingOffer(input: $input) { id } }",
            new { input = new { offerId = outsideOfferId, offerVersion = version } }, other.Token);
        await Task.WhenAll(merge, reject);

        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var offer in await after.BuildingSaleOffers.Where(o => o.Id == outsideOfferId || o.Id == ownOfferId).ToListAsync())
        {
            Assert.Equal((BuildingSaleOfferStatus.Rejected, merger.CompanyId, 0m), (offer.Status, offer.BuyerCompanyId, offer.EscrowAmount));
        }

        Assert.Equal(before + 500m, await MergerCashAsync(after));
    }

    /// <summary>A company's contracts for the same goods, as after a merger, fill the free unit rather than a full one.</summary>
    [Fact]
    public async Task AContractDelivery_GoesToThePurchaseUnitWithRoom()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 933);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var (contractId, roomyUnitId) = (Guid.NewGuid(), Guid.NewGuid());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var buildingId = buyer.Buildings[0];
            var full = await db.BuildingUnits.SingleAsync(u => u.BuildingId == buildingId && u.UnitType == UnitType.Purchase);
            full.ResourceTypeId = world.ResourceTypeId;
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = roomyUnitId, BuildingId = buildingId, UnitType = UnitType.Purchase, GridX = 3, Level = 1,
                ResourceTypeId = world.ResourceTypeId,
            });
            Inventory Stock(Guid building, Guid unit, decimal quantity) => new()
            {
                Id = Guid.NewGuid(), BuildingId = building, BuildingUnitId = unit, ResourceTypeId = world.ResourceTypeId, Quantity = quantity,
            };
            db.Inventories.Add(Stock(buildingId, full.Id, 1_000_000m));
            var cityId = (await db.Buildings.SingleAsync(b => b.Id == buildingId)).CityId;
            var ruin = new Building
            {
                Id = Guid.NewGuid(), CompanyId = buyer.CompanyId, CityId = cityId, Type = BuildingType.SalesShop,
                Name = "Ruin", DestroyedAtUtc = DateTime.UtcNow,
            };
            db.Buildings.Add(ruin);
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = Guid.NewGuid(), BuildingId = ruin.Id, UnitType = UnitType.Purchase, Level = 4, ResourceTypeId = world.ResourceTypeId,
            });
            var source = await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId);
            source.UnitType = UnitType.B2BSales;
            db.Inventories.Add(Stock(source.BuildingId, source.Id, 10m));
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = source.Id, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 2m, PricePerUnit = 1m,
                DurationTicks = 5, RemainingTicks = 5, CurrencyCode = world.CityCurrency, Status = SupplyContractStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(2m, (await after.SupplyContracts.SingleAsync(c => c.Id == contractId)).TotalDeliveredQuantity);
        Assert.True(await after.Inventories.AnyAsync(i => i.BuildingUnitId == roomyUnitId && i.Quantity > 0m));
    }

    /// <summary>A merger takes over debts and running contracts, closes what would be owed to oneself and drops open offers.</summary>
    [Fact]
    public async Task AMerger_TakesOverDebtsAndContracts()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 932);
        var (merger, other) = (world.Players[1], world.Players[2]);
        var absorbedId = Guid.NewGuid();
        var (offerId, internalLoanId, outsideLoanId, runningId, openId, campaignId) =
            (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var playerId = (await db.Companies.SingleAsync(c => c.Id == merger.CompanyId)).PlayerId;
            db.Companies.Add(new Company { Id = absorbedId, PlayerId = playerId, Name = "Absorbed" });
            db.Shareholdings.Add(new Shareholding { Id = Guid.NewGuid(), CompanyId = absorbedId, OwnerPlayerId = playerId, ShareCount = 10_000m });
            db.LoanOffers.Add(new LoanOffer
            {
                Id = offerId, BankBuildingId = world.BankBuildingId, LenderCompanyId = merger.CompanyId, UsedCapacity = 300m, TotalCapacity = 1_000m,
            });
            Loan NewLoan(Guid id, Guid lender, decimal principal) => new()
            {
                Id = id, LoanOfferId = offerId, BankBuildingId = world.BankBuildingId, BorrowerCompanyId = absorbedId,
                LenderCompanyId = lender, OriginalPrincipal = principal, RemainingPrincipal = principal,
            };
            var internalLoanSeed = NewLoan(internalLoanId, merger.CompanyId, 100m);
            var collateral = await db.Buildings.SingleAsync(b => b.Id == merger.Buildings[0]);
            collateral.IsForSale = true;
            collateral.AskingPrice = 1_000m;
            (internalLoanSeed.Status, internalLoanSeed.CollateralBuildingId) = (LoanStatus.Overdue, collateral.Id);
            db.Loans.AddRange(internalLoanSeed, NewLoan(outsideLoanId, other.CompanyId, 200m));
            SupplyContract NewContract(Guid id, string status) => new()
            {
                Id = id, SellerCompanyId = other.CompanyId, BuyerCompanyId = absorbedId, SellerBuildingUnitId = other.SalesUnitId,
                ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 1m, PricePerUnit = 10m, DurationTicks = 5,
                RemainingTicks = 5, CurrencyCode = world.CityCurrency, Status = status,
            };
            db.SupplyContracts.AddRange(
                NewContract(runningId, SupplyContractStatus.Active), NewContract(openId, SupplyContractStatus.Pending));
            (await db.BuildingUnits.SingleAsync(u => u.BuildingId == other.Buildings[0] && u.UnitType == UnitType.Purchase))
                .VendorLockCompanyId = absorbedId;
            db.MediaHouseUnits.Add(new MediaHouseUnit { Id = campaignId, BuildingId = other.Buildings[0], TargetCompanyId = absorbedId });
            await db.SaveChangesAsync();
        }

        await RunAsync(client, merger.Token,
            "mutation($input: MergeCompanyInput!) { mergeCompany(input: $input) { destinationCompanyId } }",
            new { input = new { targetCompanyId = absorbedId, destinationCompanyId = merger.CompanyId } });

        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        var internalLoan = await after.Loans.SingleAsync(l => l.Id == internalLoanId);
        Assert.Equal((LoanStatus.Repaid, 0m), (internalLoan.Status, internalLoan.RemainingPrincipal));
        Assert.False((await after.Buildings.SingleAsync(b => b.Id == merger.Buildings[0])).IsForSale);
        var outsideLoan = await after.Loans.SingleAsync(l => l.Id == outsideLoanId);
        Assert.Equal((merger.CompanyId, 200m), (outsideLoan.BorrowerCompanyId, outsideLoan.RemainingPrincipal));
        Assert.Equal(200m, (await after.LoanOffers.SingleAsync(o => o.Id == offerId)).UsedCapacity);
        var running = await after.SupplyContracts.SingleAsync(c => c.Id == runningId);
        Assert.Equal((SupplyContractStatus.Active, merger.CompanyId), (running.Status, running.BuyerCompanyId));
        Assert.Equal(SupplyContractStatus.Cancelled, (await after.SupplyContracts.SingleAsync(c => c.Id == openId)).Status);
        Assert.Equal(1, await after.PlayerNotifications.CountAsync(n => n.Type == PlayerNotificationType.VendorLockCompanyMerged));
        var campaign = await after.MediaHouseUnits.SingleAsync(u => u.Id == campaignId);
        Assert.Equal((merger.CompanyId, false), (campaign.TargetCompanyId, campaign.IsActive));
    }
}
