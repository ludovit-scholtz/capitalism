using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// Goods under way keep their room: the exchange fills only the rest, the delivery still fits, and a route the buyer
    /// no longer accepts holds nothing.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GoodsUnderWay_HoldTheUnitsRoomOnlyWhileOrdered(bool stillOrdered)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, stillOrdered ? 950 : 951);
        var seller = world.Players[0];
        var (destinationId, unitId, routeId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var capacity = GameConstants.GetUnitHoldingCapacity(UnitType.Purchase, 1);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var home = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == seller.Buildings[0]);
            var abroad = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.Id != home.CityId);
            var account = NewAccount(seller.CompanyId, abroad.CurrencyCode, 1_000_000m);
            db.BankAccounts.Add(account);
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = seller.CompanyId, CityId = abroad.Id, Type = BuildingType.Factory, Name = "Held",
                Latitude = abroad.Latitude, Longitude = abroad.Longitude, BuiltAtUtc = DateTime.UtcNow, BankAccountId = account.Id,
            });
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = unitId, BuildingId = destinationId, UnitType = UnitType.Purchase, ResourceTypeId = world.ResourceTypeId,
                MaxPrice = 1_000_000m, PurchaseSource = "EXCHANGE", Level = 1,
            });
            // Another player's route would need the buyer's lock and price; this one is the company's own, or nobody's.
            db.InterCityTradeRoutes.Add(new InterCityTradeRoute
            {
                Id = routeId, CompanyId = stillOrdered ? seller.CompanyId : world.Players[1].CompanyId,
                SourceBuildingId = seller.Buildings[0], SourceBuildingUnitId = seller.SalesUnitId,
                DestinationBuildingId = destinationId, DestinationBuildingUnitId = unitId,
                ResourceTypeId = world.ResourceTypeId, Quantity = capacity, PricePerUnit = 0m,
                Status = TradeRouteStatus.InTransit, ExpectedArrivalTick = long.MaxValue,
            });
            await db.SaveChangesAsync();
        }

        if (stillOrdered)
        {
            var (cityId, accountId) = await ExchangeSourceAsync(factory, destinationId);
            var manual = await RunAsync(client, seller.Token,
                "mutation($input: BuyFromExchangeInput!) { buyFromExchange(input: $input) { success errorCode } }",
                new
                {
                    input = new
                    {
                        sourceCityId = cityId, resourceTypeId = world.ResourceTypeId, quantity = 1m,
                        targetBuildingUnitId = unitId, bankAccountId = accountId,
                    },
                });
            Assert.Equal("INSUFFICIENT_UNIT_CAPACITY", manual.GetProperty("buyFromExchange").GetProperty("errorCode").GetString());
        }

        await TickAsync(factory);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bought = await db.Inventories.Where(i => i.BuildingUnitId == unitId).SumAsync(i => i.Quantity);
            if (stillOrdered)
                Assert.Equal(0m, bought);
            else
                Assert.True(bought > 0m, "a route nobody ordered must not hold the unit");

            (await db.InterCityTradeRoutes.SingleAsync(r => r.Id == routeId)).ExpectedArrivalTick = 0;
            await db.SaveChangesAsync();
        }

        if (!stillOrdered)
            return;

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var route = await verify.ServiceProvider.GetRequiredService<AppDbContext>()
            .InterCityTradeRoutes.AsNoTracking().SingleAsync(r => r.Id == routeId);
        Assert.Equal(TradeRouteStatus.Delivered, route.Status);
    }

    private static async Task<(Guid CityId, Guid AccountId)> ExchangeSourceAsync(ApiWebApplicationFactory factory, Guid buildingId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var building = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Buildings.AsNoTracking()
            .SingleAsync(b => b.Id == buildingId);
        return (building.CityId, building.BankAccountId!.Value);
    }

    [Fact]
    public async Task ARouteThatWouldNotFit_IsRefused()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 952);
        var seller = world.Players[0];
        var (destinationId, unitId) = (Guid.NewGuid(), Guid.NewGuid());
        var capacity = GameConstants.GetUnitHoldingCapacity(UnitType.Purchase, 1);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var home = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == seller.Buildings[0]);
            var abroad = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.Id != home.CityId);
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = seller.CompanyId, CityId = abroad.Id, Type = BuildingType.Factory, Name = "Small",
                Latitude = abroad.Latitude, Longitude = abroad.Longitude, BuiltAtUtc = DateTime.UtcNow,
            });
            // Its running costs are paid in the currency of the city it stands in.
            db.BankAccounts.Add(NewAccount(seller.CompanyId, abroad.CurrencyCode, 1_000_000m));
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = unitId, BuildingId = destinationId, UnitType = UnitType.Purchase, ResourceTypeId = world.ResourceTypeId, Level = 1,
            });
            await db.SaveChangesAsync();
        }

        async Task<string?> ShipAsync(decimal quantity, Guid? resourceTypeId = null)
        {
            var result = await RunAsync(client, seller.Token,
                "mutation($input: CreateTradeRouteInput!) { createTradeRoute(input: $input) { errorCode } }",
                new
                {
                    input = new
                    {
                        companyId = seller.CompanyId, sourceBuildingId = seller.Buildings[0], sourceBuildingUnitId = seller.SalesUnitId,
                        destinationBuildingId = destinationId, destinationBuildingUnitId = unitId,
                        resourceTypeId = resourceTypeId ?? world.ResourceTypeId, quantity, pricePerUnit = 0m,
                    },
                });
            return result.GetProperty("createTradeRoute").GetProperty("errorCode").GetString();
        }

        // Requests racing for the same room: one wins, though the stock would serve them all.
        var race = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ShipAsync(capacity)));
        Assert.Single(race, code => code is null);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.InterCityTradeRoutes.RemoveRange(db.InterCityTradeRoutes.Where(r => r.DestinationBuildingUnitId == unitId));
            await db.SaveChangesAsync();
        }

        Assert.Null(await ShipAsync(capacity - 1m));
        Assert.Equal("DESTINATION_FULL", await ShipAsync(2m));
        Assert.Null(await ShipAsync(1m));

        // Switched to another item, the unit holds nothing for the old one, which goes back on arrival.
        Guid other;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            other = await db.ResourceTypes.Where(r => r.Id != world.ResourceTypeId).OrderBy(r => r.Name).Select(r => r.Id).FirstAsync();
            (await db.BuildingUnits.SingleAsync(u => u.Id == unitId)).ResourceTypeId = other;
            db.Inventories.Add(new Inventory
            {
                Id = Guid.NewGuid(), BuildingId = seller.Buildings[0], BuildingUnitId = seller.SalesUnitId,
                ResourceTypeId = other, Quantity = capacity, Quality = 0.5m,
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal("BUYER_NOT_ORDERING", await ShipAsync(1m));
        Assert.Null(await ShipAsync(capacity, other));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var route in await db.InterCityTradeRoutes.Where(r => r.DestinationBuildingUnitId == unitId).ToListAsync())
                route.ExpectedArrivalTick = 0;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var routes = await verify.ServiceProvider.GetRequiredService<AppDbContext>().InterCityTradeRoutes.AsNoTracking()
            .Where(r => r.DestinationBuildingUnitId == unitId).ToListAsync();
        Assert.Equal(TradeRouteStatus.Delivered, routes.Single(r => r.ResourceTypeId == other).Status);
        Assert.All(routes.Where(r => r.ResourceTypeId == world.ResourceTypeId), r => Assert.Equal(TradeRouteStatus.Failed, r.Status));
    }
}
