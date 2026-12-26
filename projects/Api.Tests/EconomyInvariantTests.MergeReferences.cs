using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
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
        var campaign = await after.MediaHouseUnits.SingleAsync(u => u.Id == campaignId);
        Assert.Equal((merger.CompanyId, false), (campaign.TargetCompanyId, campaign.IsActive));
    }
}
