using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// Every row a tick writes is filed on the account whose balance moved, including payments too large for one account.
    /// </summary>
    [Fact]
    public async Task TickRows_AreFiledOnTheAccountThatPaid()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 920);
        var (shipper, seller, buyer, receiver) = (world.Players[0], world.Players[1], world.Players[2], world.Players[3]);
        var contractId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tick = (await db.GameStates.AsNoTracking().SingleAsync()).CurrentTick;
            // 1,200,000 each: more than the buyer's largest account holds.
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = seller.SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 10m,
                PricePerUnit = 120_000m, DurationTicks = 5, RemainingTicks = 5, StartTick = tick,
                CurrencyCode = world.CityCurrency, Status = SupplyContractStatus.Active,
            });
            var destination = await db.BuildingUnits.FirstAsync(u => u.BuildingId == receiver.Buildings[0] && u.UnitType == UnitType.Purchase);
            (destination.MaxPrice, destination.VendorLockCompanyId) = (120_000m, shipper.CompanyId); // the buyer's order
            db.InterCityTradeRoutes.Add(new InterCityTradeRoute
            {
                Id = Guid.NewGuid(), CompanyId = shipper.CompanyId, SourceBuildingId = shipper.Buildings[0],
                SourceBuildingUnitId = shipper.SalesUnitId, DestinationBuildingId = receiver.Buildings[0],
                DestinationBuildingUnitId = destination.Id, ResourceTypeId = world.ResourceTypeId, Quantity = 10m,
                PricePerUnit = 120_000m, ScheduledDepartureTick = tick, ExpectedArrivalTick = tick, Status = TradeRouteStatus.InTransit,
            });
            await db.SaveChangesAsync();
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Startup drops a building's link to another company's account.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Buildings.Single(b => b.Id == receiver.Buildings[0]).BankAccountId = buyer.AccountA;
            var listingId = Guid.NewGuid();
            db.EnergyListings.Add(new EnergyListing
            {
                Id = listingId, BuildingId = receiver.Buildings[0], CompanyId = buyer.CompanyId,
                CityId = db.Buildings.Single(b => b.Id == receiver.Buildings[0]).CityId, CapacityKw = 10m, IsActive = true,
            });
            await db.SaveChangesAsync();
            await AppDbInitializer.ClearForeignBuildingAccountsAsync(db);
            Assert.False((await db.EnergyListings.AsNoTracking().SingleAsync(l => l.Id == listingId)).IsActive);
            Assert.Null((await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == receiver.Buildings[0])).BankAccountId);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // As after a sale: the source building still points at another company's account, which must not be paid.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Buildings.SingleAsync(b => b.Id == shipper.Buildings[0])).BankAccountId = buyer.AccountB;
            await db.SaveChangesAsync();
        }

        var books = await ReadBooksAsync(factory);
        await TickAsync(factory);

        await AssertEachAccountMatchesItsRowsAsync(factory, books);
        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var payments = await after.LedgerEntries.AsNoTracking()
            .Where(e => e.CompanyId == buyer.CompanyId && e.Category == LedgerCategory.SupplyContractPayment)
            .ToListAsync();
        Assert.Equal(2, payments.Count);
        Assert.Equal(-1_200_000m, payments.Sum(e => e.Amount));
        Assert.True(await after.LedgerEntries.AnyAsync(e => e.CompanyId == shipper.CompanyId && e.Category == LedgerCategory.Revenue && e.Amount == 1_200_000m));
    }
}
