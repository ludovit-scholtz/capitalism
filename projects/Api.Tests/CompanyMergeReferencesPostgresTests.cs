using Api.Configuration;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Api.Tests;

/// <summary>
/// History keeps its company by restricting foreign keys, which EF InMemory ignores, so removing an absorbed company that
/// has sales, loans, contracts and campaigns is checked on real PostgreSQL (opt-in locally, runs in CI).
/// </summary>
public sealed class CompanyMergeReferencesPostgresTests
{
    [PostgresFact]
    public async Task AbsorbedCompanyWithHistory_CanBeRemoved()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!)
        {
            Database = $"merge_{Guid.NewGuid():N}",
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync();
            var seed = Options.Create(new SeedDataOptions
            {
                AdminEmail = "admin@merge-test.local", AdminDisplayName = "Merge Test Admin", AdminPassword = "TestPassword123!",
            });
            await new AppDbInitializer(db, seed, TestHelpers.CreateFallbackNbsService()).InitializeAsync();

            var city = await db.Cities.OrderBy(c => c.Name).FirstAsync();
            var resource = await db.ResourceTypes.OrderBy(r => r.Name).FirstAsync();
            var product = await db.ProductTypes.OrderBy(p => p.Name).FirstAsync();
            var player = new Player { Id = Guid.NewGuid(), Email = "merge@test.com", DisplayName = "Merge", PasswordHash = "hash" };
            var absorbed = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Absorbed" };
            var survivor = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Survivor" };
            var other = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Other" };
            var building = new Building { Id = Guid.NewGuid(), CompanyId = absorbed.Id, CityId = city.Id, Type = BuildingType.Bank, Name = "Bank" };
            var unit = new BuildingUnit { Id = Guid.NewGuid(), BuildingId = building.Id, UnitType = UnitType.B2BSales, Level = 1 };
            var offer = new LoanOffer { Id = Guid.NewGuid(), BankBuildingId = building.Id, LenderCompanyId = absorbed.Id, UsedCapacity = 20m };
            Loan NewLoan(Company borrower) => new()
            {
                Id = Guid.NewGuid(), LoanOfferId = offer.Id, BankBuildingId = building.Id, BorrowerCompanyId = borrower.Id,
                LenderCompanyId = absorbed.Id, OriginalPrincipal = 10m, RemainingPrincipal = 10m,
            };
            var contract = new GovernmentContract
            {
                Id = Guid.NewGuid(), CityId = city.Id, WinnerCompanyId = absorbed.Id,
                Status = GovernmentContractStatus.Awarded,
                ProductTypeId = product.Id,
            };
            var media = new MediaHouseUnit { Id = Guid.NewGuid(), BuildingId = building.Id, TargetCompanyId = absorbed.Id };
            db.AddRange(player, absorbed, survivor, other, building, unit, offer, NewLoan(survivor), NewLoan(other), contract, media);
            db.Add(new ContractFulfillment { Id = Guid.NewGuid(), ContractId = contract.Id, CompanyId = absorbed.Id });
            db.Add(new BrandQualityRecord { Id = Guid.NewGuid(), BuildingId = building.Id, MediaHouseUnitId = media.Id, TargetCompanyId = absorbed.Id });
            db.Add(new PublicSalesRecord
            {
                Id = Guid.NewGuid(), BuildingUnitId = unit.Id, BuildingId = building.Id, CompanyId = absorbed.Id, CityId = city.Id,
            });
            db.Add(new SupplyContract
            {
                Id = Guid.NewGuid(), SellerCompanyId = absorbed.Id, BuyerCompanyId = survivor.Id, SellerBuildingUnitId = unit.Id,
                ResourceTypeId = resource.Id, CurrencyCode = "USD", Status = SupplyContractStatus.Active,
            });
            ContractBid Bid(Company company, decimal price) => new()
            {
                Id = Guid.NewGuid(), ContractId = contract.Id, CompanyId = company.Id, BidPricePerUnit = price,
            };
            db.AddRange(Bid(absorbed, 10m), Bid(survivor, 18m));
            db.Add(new InterCityTradeRoute
            {
                Id = Guid.NewGuid(), CompanyId = absorbed.Id, SourceBuildingId = building.Id, DestinationBuildingId = building.Id,
                SourceBuildingUnitId = unit.Id, DestinationBuildingUnitId = unit.Id,
                ResourceTypeId = resource.Id,
            });
            db.Add(new DividendPayment { Id = Guid.NewGuid(), CompanyId = other.Id, RecipientCompanyId = absorbed.Id, TotalAmount = 1m });
            db.Add(new EnergyListing { Id = Guid.NewGuid(), BuildingId = building.Id, CompanyId = absorbed.Id, CityId = city.Id });
            db.Add(new CompanyCityUnlock { Id = Guid.NewGuid(), CompanyId = absorbed.Id, CityId = city.Id });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            var target = await db.Companies.SingleAsync(c => c.Id == absorbed.Id);
            var destination = await db.Companies.SingleAsync(c => c.Id == survivor.Id);
            (await db.Buildings.SingleAsync(b => b.Id == building.Id)).CompanyId = survivor.Id;
            await CompanyMergeReferences.MoveAsync(db, target, destination, 1);
            db.Companies.Remove(target);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            Assert.False(await db.Companies.AnyAsync(c => c.Id == absorbed.Id));
            Assert.Equal(survivor.Id, (await db.PublicSalesRecords.SingleAsync()).CompanyId);
            Assert.Equal(survivor.Id, (await db.InterCityTradeRoutes.SingleAsync()).CompanyId);
            Assert.Equal(survivor.Id, (await db.BrandQualityRecords.SingleAsync()).TargetCompanyId);
            Assert.Equal(survivor.Id, (await db.DividendPayments.SingleAsync()).RecipientCompanyId);
            Assert.Equal(survivor.Id, (await db.EnergyListings.SingleAsync()).CompanyId);
            var bid = await db.ContractBids.SingleAsync();
            Assert.Equal((survivor.Id, 10m), (bid.CompanyId, bid.BidPricePerUnit));
            Assert.Equal(survivor.Id, (await db.CompanyCityUnlocks.SingleAsync()).CompanyId);
            Assert.Equal(survivor.Id, (await db.ContractFulfillments.SingleAsync()).CompanyId);
            Assert.All(await db.Loans.ToListAsync(), loan => Assert.Equal(survivor.Id, loan.LenderCompanyId));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
