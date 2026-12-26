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
}
