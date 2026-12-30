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
    /// A route that would arrive during the unit's upgrade is refused, and a running event's shipping multiplier is in both
    /// the quoted and the recorded estimate.
    /// </summary>
    [Fact]
    public async Task ARouteArrivingDuringAnUpgrade_IsRefused_AndEventsCountInTheEstimate()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 953);
        var seller = world.Players[0];
        var (destinationId, unitId, planId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var home = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == seller.Buildings[0]);
            var abroad = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.Id != home.CityId);
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = seller.CompanyId, CityId = abroad.Id, Type = BuildingType.Factory, Name = "Upgrading",
                Latitude = abroad.Latitude, Longitude = abroad.Longitude, BuiltAtUtc = DateTime.UtcNow,
            });
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = unitId, BuildingId = destinationId, UnitType = UnitType.Purchase, ResourceTypeId = world.ResourceTypeId, Level = 1,
            });
            db.BuildingConfigurationPlans.Add(new BuildingConfigurationPlan
            {
                Id = planId, BuildingId = destinationId, AppliesAtTick = long.MaxValue, TotalTicksRequired = 1,
                Units =
                [
                    new BuildingConfigurationPlanUnit
                    {
                        Id = Guid.NewGuid(), UnitType = UnitType.Purchase, IsChanged = true, TicksRequired = 1,
                        AppliesAtTick = long.MaxValue,
                    },
                ],
            });
            await db.SaveChangesAsync();
        }

        async Task<decimal> QuoteAsync()
        {
            var result = await RunAsync(client, seller.Token,
                "query($s: UUID!, $d: UUID!, $r: UUID) { estimateTradeRoute(sourceBuildingId: $s, destinationBuildingId: $d, resourceTypeId: $r, quantity: 10) { totalShippingCost } }",
                new { s = seller.Buildings[0], d = destinationId, r = world.ResourceTypeId });
            return result.GetProperty("estimateTradeRoute").GetProperty("totalShippingCost").GetDecimal();
        }

        async Task<System.Text.Json.JsonElement> ShipAsync()
            => (await RunAsync(client, seller.Token,
                "mutation($input: CreateTradeRouteInput!) { createTradeRoute(input: $input) { errorCode route { shippingCostEstimate } } }",
                new
                {
                    input = new
                    {
                        companyId = seller.CompanyId, sourceBuildingId = seller.Buildings[0], sourceBuildingUnitId = seller.SalesUnitId,
                        destinationBuildingId = destinationId, destinationBuildingUnitId = unitId,
                        resourceTypeId = world.ResourceTypeId, quantity = 10m, pricePerUnit = 0m,
                    },
                })).GetProperty("createTradeRoute");

        Assert.Equal("DESTINATION_UPGRADING", (await ShipAsync()).GetProperty("errorCode").GetString());

        // Put off for lack of funds, it is retried next tick and may still be running when the goods arrive.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var planned = await db.BuildingConfigurationPlanUnits.SingleAsync(u => u.BuildingConfigurationPlanId == planId);
            var now = (await db.GameStates.SingleAsync()).CurrentTick;
            (planned.StartedAtTick, planned.TicksRequired, planned.AppliesAtTick) = (now - 10, 5, now + 1);
            await db.SaveChangesAsync();
        }

        Assert.Equal("DESTINATION_UPGRADING", (await ShipAsync()).GetProperty("errorCode").GetString());
        var calm = await QuoteAsync();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BuildingConfigurationPlans.Remove(
                await db.BuildingConfigurationPlans.Include(p => p.Units).SingleAsync(p => p.Id == planId));
            db.GlobalEvents.Add(new GlobalEvent
            {
                Id = Guid.NewGuid(), EventType = GlobalEventType.TradeWar, Severity = GlobalEventSeverity.Moderate,
                Title = "Tariffs", Description = "Shipping costs more.", IsActive = true,
                StartTick = (await db.GameStates.SingleAsync()).CurrentTick, DurationTicks = 100, TradeRouteMultiplier = 1.5m,
            });
            // Over before the goods could arrive, so it is not in the estimate.
            db.GlobalEvents.Add(new GlobalEvent
            {
                Id = Guid.NewGuid(), EventType = GlobalEventType.SupplyChainDisruption, Severity = GlobalEventSeverity.Major,
                Title = "Ending", Description = "Ends next tick.", IsActive = true,
                StartTick = (await db.GameStates.SingleAsync()).CurrentTick, DurationTicks = 1, TradeRouteMultiplier = 2m,
            });
            await db.SaveChangesAsync();
        }

        var quoted = await QuoteAsync();
        Assert.InRange(quoted, calm * 1.5m - 0.01m, calm * 1.5m + 0.01m);
        var route = (await ShipAsync()).GetProperty("route");
        Assert.InRange(route.GetProperty("shippingCostEstimate").GetDecimal(), quoted - 0.01m, quoted + 0.01m);
    }

    /// <summary>Goods that left a factory arrive although it was demolished while they were on the way.</summary>
    [Fact]
    public async Task GoodsInTransit_ArriveAfterTheirSourceIsDemolished()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 975);
        var seller = world.Players[0];
        var (destinationId, unitId) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var home = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == seller.Buildings[0]);
            var abroad = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.Id != home.CityId);
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = seller.CompanyId, CityId = abroad.Id, Type = BuildingType.Factory, Name = "Abroad",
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

        await RunAsync(client, seller.Token,
            "mutation($input: CreateTradeRouteInput!) { createTradeRoute(input: $input) { errorCode } }",
            new
            {
                input = new
                {
                    companyId = seller.CompanyId, sourceBuildingId = seller.Buildings[0], sourceBuildingUnitId = seller.SalesUnitId,
                    destinationBuildingId = destinationId, destinationBuildingUnitId = unitId,
                    resourceTypeId = world.ResourceTypeId, quantity = 10m, pricePerUnit = 0m,
                },
            });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var route = await db.InterCityTradeRoutes.SingleAsync(r => r.DestinationBuildingUnitId == unitId);
            route.ExpectedArrivalTick = (await db.GameStates.SingleAsync()).CurrentTick;
            (await db.Buildings.SingleAsync(b => b.Id == seller.Buildings[0])).DestroyedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var arrived = await after.InterCityTradeRoutes.AsNoTracking().SingleAsync(r => r.DestinationBuildingUnitId == unitId);
        Assert.Equal((TradeRouteStatus.Delivered, (string?)null), (arrived.Status, arrived.FailureReason));
    }

    /// <summary>A player's own companies choose any price, so it does not restate what the goods cost.</summary>
    [Fact]
    public async Task ARouteBetweenAPlayersOwnCompanies_KeepsTheCostOfTheGoods()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 954);
        var seller = world.Players[0];
        var (companyId, destinationId, unitId) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var owner = await db.Companies.AsNoTracking().SingleAsync(c => c.Id == seller.CompanyId);
            var home = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == seller.Buildings[0]);
            db.Companies.Add(new Company { Id = companyId, PlayerId = owner.PlayerId, Name = "Sister" });
            var account = NewAccount(companyId, world.CityCurrency, 100_000m);
            db.BankAccounts.Add(account);
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = companyId, CityId = home.CityId, Type = BuildingType.Factory, Name = "Sister works",
                Latitude = home.Latitude, Longitude = home.Longitude, BuiltAtUtc = DateTime.UtcNow, BankAccountId = account.Id,
            });
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = unitId, BuildingId = destinationId, UnitType = UnitType.Purchase, ResourceTypeId = world.ResourceTypeId,
                PurchaseSource = "LOCAL", Level = 1,
            });
            db.InterCityTradeRoutes.Add(new InterCityTradeRoute
            {
                Id = Guid.NewGuid(), CompanyId = seller.CompanyId, SourceBuildingId = seller.Buildings[0],
                SourceBuildingUnitId = seller.SalesUnitId, DestinationBuildingId = destinationId,
                DestinationBuildingUnitId = unitId, ResourceTypeId = world.ResourceTypeId, Quantity = 10m,
                PricePerUnit = 0m, SourcingCostTotal = 50m, Status = TradeRouteStatus.InTransit,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var stock = await verify.ServiceProvider.GetRequiredService<AppDbContext>().Inventories.AsNoTracking()
            .SingleAsync(i => i.BuildingUnitId == unitId);
        Assert.Equal((10m, 50m), (stock.Quantity, stock.SourcingCostTotal));
    }
}
