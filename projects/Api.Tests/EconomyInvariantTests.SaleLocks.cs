using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>A vendor lock is the owner's order, so it does not pass to the buyer, not even from a queued configuration.</summary>
    [Fact]
    public async Task ASoldBuilding_DropsTheSellersVendorLocks_IncludingQueuedOnes()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 925);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var (buildingId, vendorId) = (seller.Buildings[0], world.Players[3].CompanyId);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.BuildingUnits.SingleAsync(u => u.BuildingId == buildingId && u.UnitType == UnitType.Purchase)).VendorLockCompanyId = vendorId;
            var plan = new BuildingConfigurationPlan { Id = Guid.NewGuid(), BuildingId = buildingId, AppliesAtTick = 1_000, TotalTicksRequired = 1 };
            db.BuildingConfigurationPlans.Add(plan);
            db.BuildingConfigurationPlanUnits.Add(new BuildingConfigurationPlanUnit
            {
                Id = Guid.NewGuid(), BuildingConfigurationPlanId = plan.Id, UnitType = UnitType.Purchase, VendorLockCompanyId = vendorId,
            });
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = Guid.NewGuid(), BuildingId = buildingId, UnitType = UnitType.Marketing, GridX = 2, Level = 1,
                Budget = 5_000m, MediaHouseBuildingId = world.BankBuildingId,
            });
            db.MediaHouseUnits.Add(new MediaHouseUnit
            {
                Id = Guid.NewGuid(), BuildingId = buildingId, TargetCompanyId = seller.CompanyId, CampaignBudgetPerTick = 100m,
            });
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = Guid.NewGuid(), SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = seller.SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 1m,
                PricePerUnit = 10m, DurationTicks = 5, RemainingTicks = 5, PenaltyRatePercent = 100m,
                CurrencyCode = world.CityCurrency, Status = SupplyContractStatus.Pending,
            });
            await db.SaveChangesAsync();
        }

        await RunAsync(client, seller.Token,
            "mutation($input: SetBuildingForSaleInput!) { setBuildingForSale(input: $input) { id } }",
            new { input = new { buildingId, isForSale = true, askingPrice = 500_000m } });
        var offer = (await RunAsync(client, buyer.Token,
            "mutation($input: MakeOfferOnBuildingInput!) { makeOfferOnBuilding(input: $input) { id offerVersion } }",
            new { input = new { buildingId, buyerCompanyId = buyer.CompanyId, offeredPrice = 500_000m } }))
            .GetProperty("makeOfferOnBuilding");
        await RunAsync(client, seller.Token,
            "mutation($input: AcceptBuildingOfferInput!) { acceptBuildingOffer(input: $input) { building { id } } }",
            new { input = new { offerId = offer.GetProperty("id").GetString(), offerVersion = offer.GetProperty("offerVersion").GetString() } });

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(buyer.CompanyId, (await after.Buildings.AsNoTracking().SingleAsync(b => b.Id == buildingId)).CompanyId);
        Assert.False(await after.BuildingUnits.AnyAsync(u => u.BuildingId == buildingId && u.VendorLockCompanyId != null));
        Assert.False(await after.BuildingConfigurationPlanUnits.AnyAsync(u => u.VendorLockCompanyId != null));
        Assert.False(await after.BuildingUnits.AnyAsync(u => u.BuildingId == buildingId && (u.Budget != null || u.MediaHouseBuildingId != null)));
        Assert.False(await after.MediaHouseUnits.AnyAsync(u => u.BuildingId == buildingId && u.IsActive));
        Assert.Equal(SupplyContractStatus.Cancelled, (await after.SupplyContracts.AsNoTracking().SingleAsync()).Status);
    }

    /// <summary>The unit a contract ships from can change hands; its stock then belongs to the new owner.</summary>
    [Fact]
    public async Task ASupplyContract_ShipsNothingFromABuildingTheSellerNoLongerOwns()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 926);
        var (seller, buyer, newOwner) = (world.Players[1], world.Players[2], world.Players[3]);
        var contractId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Buildings.SingleAsync(b => b.Id == seller.Buildings[0])).CompanyId = newOwner.CompanyId;
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = seller.SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 10m,
                PricePerUnit = 10m, DurationTicks = 5, RemainingTicks = 5, CurrencyCode = world.CityCurrency,
                PenaltyRatePercent = 100m, Status = SupplyContractStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await after.SupplyContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.Equal(SupplyContractStatus.Cancelled, contract.Status);
        Assert.Equal((0m, 0m, 0m), (contract.TotalDeliveredQuantity, contract.TotalUndeliveredQuantity, contract.TotalPenaltyAmount));
        Assert.False(await after.LedgerEntries.AnyAsync(e =>
            e.Category == LedgerCategory.SupplyContractRevenue || e.Category == LedgerCategory.SupplyContractPenalty));
    }

    [Fact]
    public async Task AMerge_MovesOwnVendorLocksToTheSurvivor_AndLeavesOtherPlayers()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 927);
        var (owner, other) = (world.Players[1], world.Players[2]);
        var absorbedId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var playerId = (await db.Companies.SingleAsync(c => c.Id == owner.CompanyId)).PlayerId;
            db.Companies.Add(new Company { Id = absorbedId, PlayerId = playerId, Name = "Absorbed", TotalSharesIssued = 100 });
            db.Shareholdings.Add(new Shareholding { Id = Guid.NewGuid(), CompanyId = absorbedId, OwnerPlayerId = playerId, ShareCount = 100 });
            foreach (var buildingId in new[] { owner.Buildings[0], other.Buildings[0] })
            {
                (await db.BuildingUnits.SingleAsync(u => u.BuildingId == buildingId && u.UnitType == UnitType.Purchase))
                    .VendorLockCompanyId = absorbedId;
            }

            await db.SaveChangesAsync();
        }

        await RunAsync(client, owner.Token,
            "mutation($input: MergeCompanyInput!) { mergeCompany(input: $input) { destinationCompanyId } }",
            new { input = new { targetCompanyId = absorbedId, destinationCompanyId = owner.CompanyId } });

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        async Task<Guid?> LockOf(Guid buildingId) => (await after.BuildingUnits.AsNoTracking()
            .SingleAsync(u => u.BuildingId == buildingId && u.UnitType == UnitType.Purchase)).VendorLockCompanyId;
        Assert.Equal(owner.CompanyId, await LockOf(owner.Buildings[0]));
        Assert.Equal(absorbedId, await LockOf(other.Buildings[0]));
    }

    /// <summary>An offer can outlive its sales unit; accepting it would make the seller pay penalties for goods that cannot ship.</summary>
    [Fact]
    public async Task AnOfferWhoseSalesUnitIsGone_CannotBeAccepted()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 928);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var contractId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BuildingUnits.Remove(await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId));
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = seller.SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 1m,
                PricePerUnit = 10m, DurationTicks = 5, RemainingTicks = 5, CurrencyCode = world.CityCurrency,
                Status = SupplyContractStatus.Pending,
            });
            await db.SaveChangesAsync();
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(
            client, "mutation($id: UUID!) { acceptSupplyContract(id: $id) { success } }", new { id = contractId }, buyer.Token);

        Assert.Contains("SUPPLY_CONTRACT_SOURCE_GONE", result.GetProperty("errors").ToString());
    }

    [Fact]
    public async Task RemovingASalesUnit_EndsItsContractsWithoutAPenalty()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 929);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var contractId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tick = (await db.GameStates.AsNoTracking().SingleAsync()).CurrentTick;
            var unit = await db.BuildingUnits.AsNoTracking().SingleAsync(u => u.Id == seller.SalesUnitId);
            var plan = new BuildingConfigurationPlan
            {
                Id = Guid.NewGuid(), BuildingId = unit.BuildingId, SubmittedAtTick = tick, AppliesAtTick = tick, TotalTicksRequired = 1,
            };
            db.BuildingConfigurationPlans.Add(plan);
            db.BuildingConfigurationPlanRemovals.Add(new BuildingConfigurationPlanRemoval
            {
                Id = Guid.NewGuid(), BuildingConfigurationPlanId = plan.Id, GridX = unit.GridX, GridY = unit.GridY, StartedAtTick = tick,
                AppliesAtTick = tick, TicksRequired = 1,
            });
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = unit.Id, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 1m, PricePerUnit = 10m,
                DurationTicks = 5, RemainingTicks = 5, PenaltyRatePercent = 100m, CurrencyCode = world.CityCurrency,
                Status = SupplyContractStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await after.BuildingUnits.AnyAsync(u => u.Id == seller.SalesUnitId));
        var contract = await after.SupplyContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.Equal((SupplyContractStatus.Cancelled, 0m), (contract.Status, contract.TotalPenaltyAmount));
    }
}
