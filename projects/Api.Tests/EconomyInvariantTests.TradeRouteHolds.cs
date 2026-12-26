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

    /// <summary>A contract seller kept out by room the buyer holds is neither fined nor counted down.</summary>
    [Theory]
    [InlineData(0.0, 2000.0)]
    [InlineData(5.0, 2000.0)]
    [InlineData(0.0, 9.0)]
    public async Task AContract_BlockedByGoodsUnderWay_IsNotCounted(double room, double sellerStock)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 954 + (int)room + (sellerStock < 10 ? 1 : 0));
        var (seller, buyer) = (world.Players[0], world.Players[1]);
        var contractId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var unit = await db.BuildingUnits.FirstAsync(u => u.BuildingId == buyer.Buildings[0] && u.UnitType == UnitType.Purchase);
            db.Inventories.RemoveRange(db.Inventories.Where(i => i.BuildingUnitId == unit.Id));
            // Nothing but the contract fills the unit.
            (unit.MaxPrice, unit.PurchaseSource, unit.VendorLockCompanyId) = (0m, "LOCAL", null);
            (await db.Inventories.SingleAsync(i => i.BuildingUnitId == seller.SalesUnitId)).Quantity = (decimal)sellerStock;
            db.InterCityTradeRoutes.Add(new InterCityTradeRoute
            {
                Id = Guid.NewGuid(), CompanyId = buyer.CompanyId, SourceBuildingId = buyer.Buildings[0],
                SourceBuildingUnitId = buyer.SalesUnitId, DestinationBuildingId = buyer.Buildings[0],
                DestinationBuildingUnitId = unit.Id, ResourceTypeId = world.ResourceTypeId,
                Quantity = GameConstants.GetUnitHoldingCapacity(UnitType.Purchase, unit.Level) - (decimal)room,
                Status = TradeRouteStatus.InTransit, ExpectedArrivalTick = long.MaxValue,
            });
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = seller.SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 10m,
                PricePerUnit = 1m, DurationTicks = 10, RemainingTicks = 10, PenaltyRatePercent = 50m,
                CurrencyCode = world.CityCurrency, Status = SupplyContractStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var contract = await verify.ServiceProvider.GetRequiredService<AppDbContext>()
            .SupplyContracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.Equal(10, contract.RemainingTicks);
        Assert.Equal((decimal)room, contract.TotalDeliveredQuantity);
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
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = unitId, BuildingId = destinationId, UnitType = UnitType.Purchase, ResourceTypeId = world.ResourceTypeId, Level = 1,
            });
            await db.SaveChangesAsync();
        }

        async Task<string?> ShipAsync(decimal quantity)
        {
            var result = await RunAsync(client, seller.Token,
                "mutation($input: CreateTradeRouteInput!) { createTradeRoute(input: $input) { errorCode } }",
                new
                {
                    input = new
                    {
                        companyId = seller.CompanyId, sourceBuildingId = seller.Buildings[0], sourceBuildingUnitId = seller.SalesUnitId,
                        destinationBuildingId = destinationId, destinationBuildingUnitId = unitId,
                        resourceTypeId = world.ResourceTypeId, quantity, pricePerUnit = 0m,
                    },
                });
            return result.GetProperty("createTradeRoute").GetProperty("errorCode").GetString();
        }

        Assert.Null(await ShipAsync(capacity - 1m));
        Assert.Equal("DESTINATION_FULL", await ShipAsync(2m));
        Assert.Null(await ShipAsync(1m));
    }
}
