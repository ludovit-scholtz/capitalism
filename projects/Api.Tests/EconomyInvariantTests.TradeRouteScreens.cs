using System.Text.Json;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    private const string SellersQuery =
        "query($b: UUID!, $r: UUID) { tradeRouteSellers(destinationBuildingId: $b, resourceTypeId: $r) { companyId minPrice } }";

    private const string DestinationsQuery =
        "query($u: UUID!, $r: UUID) { tradeRouteDestinations(sourceBuildingUnitId: $u, resourceTypeId: $r) { buildingId unitId maxPrice isOwn } }";

    /// <summary>
    /// The screens' path end to end: a buyer sees a public seller, locks it through the configuration mutation, and the
    /// seller then finds that unit and can ship to it.
    /// </summary>
    [Fact]
    public async Task ABuyerPicksASellerAbroad_AndTheSellerShipsToThem()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 940);
        var (seller, buyer) = (world.Players[0], world.Players[1]);
        var destinationId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var home = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == seller.Buildings[0]);
            var abroad = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.Id != home.CityId);
            db.BankAccounts.Add(NewAccount(buyer.CompanyId, abroad.CurrencyCode, 1_000_000m));
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = buyer.CompanyId, CityId = abroad.Id, Type = BuildingType.Factory, Name = "Abroad",
                Latitude = abroad.Latitude, Longitude = abroad.Longitude, BuiltAtUtc = DateTime.UtcNow,
            });
            var salesUnit = await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId);
            (salesUnit.ResourceTypeId, salesUnit.ProductTypeId) = (null, null);
            (salesUnit.SaleVisibility, salesUnit.MinPrice) = ("COMPANY", 7m);
            await db.SaveChangesAsync();
        }

        var item = new { b = destinationId, r = world.ResourceTypeId };
        var hidden = await RunAsync(client, buyer.Token, SellersQuery, item);
        Assert.Empty(hidden.GetProperty("tradeRouteSellers").EnumerateArray());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId)).SaleVisibility = "PUBLIC";
            await db.SaveChangesAsync();
        }

        var listed = await RunAsync(client, buyer.Token, SellersQuery, item);
        var offer = Assert.Single(listed.GetProperty("tradeRouteSellers").EnumerateArray().ToList());
        Assert.Equal(seller.CompanyId, offer.GetProperty("companyId").GetGuid());
        // The unit is set to no item, so its price is for none: the stock alone lists it.
        Assert.Equal(JsonValueKind.Null, offer.GetProperty("minPrice").ValueKind);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId)).ResourceTypeId = world.ResourceTypeId;
            await db.SaveChangesAsync();
        }

        var priced = await RunAsync(client, buyer.Token, SellersQuery, item);
        Assert.Equal(7m, priced.GetProperty("tradeRouteSellers")[0].GetProperty("minPrice").GetDecimal());

        var destinations = new { u = seller.SalesUnitId, r = world.ResourceTypeId };
        var before = await RunAsync(client, seller.Token, DestinationsQuery, destinations);
        Assert.DoesNotContain(Destinations(before), d => d.GetProperty("buildingId").GetGuid() == destinationId);

        var plan = await RunAsync(client, buyer.Token,
            "mutation($input: StoreBuildingConfigurationInput!) { storeBuildingConfiguration(input: $input) { appliesAtTick } }",
            new
            {
                input = new
                {
                    buildingId = destinationId,
                    units = new[]
                    {
                        new
                        {
                            unitType = UnitType.Purchase, gridX = 0, gridY = 0, resourceTypeId = world.ResourceTypeId,
                            maxPrice = 10m, vendorLockCompanyId = seller.CompanyId, purchaseSource = "LOCAL",
                            linkUp = false, linkDown = false, linkLeft = false, linkRight = false,
                            linkUpLeft = false, linkUpRight = false, linkDownLeft = false, linkDownRight = false,
                        },
                    },
                },
            });
        var appliesAt = plan.GetProperty("storeBuildingConfiguration").GetProperty("appliesAtTick").GetInt64();
        for (var attempt = 0; attempt < 50 && await CurrentTickAsync(factory) < appliesAt; attempt++)
            await TickAsync(factory);

        var after = await RunAsync(client, seller.Token, DestinationsQuery, destinations);
        var target = Destinations(after).Single(d => d.GetProperty("buildingId").GetGuid() == destinationId);
        Assert.False(target.GetProperty("isOwn").GetBoolean());
        Assert.Equal(10m, target.GetProperty("maxPrice").GetDecimal());

        var orderingUnitId = target.GetProperty("unitId").GetGuid();
        Assert.Equal("AWAITING_TRADE_ROUTE", await PreviewBlockReasonAsync(client, buyer.Token, orderingUnitId));

        await SetMaxPriceAsync(factory, orderingUnitId, null);
        Assert.Equal("LOCKED_SOURCE_UNAVAILABLE", await PreviewBlockReasonAsync(client, buyer.Token, orderingUnitId));
        await SetMaxPriceAsync(factory, orderingUnitId, 10m);

        // Stock below the buyer's minimum quality makes no route.
        await SetMinQualityAsync(factory, orderingUnitId, 0.9m);
        Assert.Equal("LOCKED_SOURCE_UNAVAILABLE", await PreviewBlockReasonAsync(client, buyer.Token, orderingUnitId));
        await SetMinQualityAsync(factory, orderingUnitId, null);

        await SetSuspendedAsync(factory, destinationId, true);
        var suspended = await RunAsync(client, seller.Token, DestinationsQuery, destinations);
        Assert.DoesNotContain(Destinations(suspended), d => d.GetProperty("buildingId").GetGuid() == destinationId);
        await SetSuspendedAsync(factory, destinationId, false);

        var sources = await RunAsync(client, seller.Token, "{ myTradeRouteSources { unitId quantity } }");
        Assert.Contains(sources.GetProperty("myTradeRouteSources").EnumerateArray().ToList(),
            s => s.GetProperty("unitId").GetGuid() == seller.SalesUnitId);

        var route = await RunAsync(client, seller.Token,
            "mutation($input: CreateTradeRouteInput!) { createTradeRoute(input: $input) { isSuccess errorCode } }",
            new
            {
                input = new
                {
                    companyId = seller.CompanyId, sourceBuildingId = seller.Buildings[0], sourceBuildingUnitId = seller.SalesUnitId,
                    destinationBuildingId = destinationId, destinationBuildingUnitId = target.GetProperty("unitId").GetGuid(),
                    resourceTypeId = world.ResourceTypeId, quantity = 1m, pricePerUnit = 10m,
                },
            });
        Assert.True(route.GetProperty("createTradeRoute").GetProperty("isSuccess").GetBoolean(), route.ToString());

        // With everything under way, the seller is still the seller.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Inventories.RemoveRange(db.Inventories.Where(i => i.BuildingUnitId == seller.SalesUnitId));
            (await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId)).ResourceTypeId = null;
            await db.SaveChangesAsync();
        }

        var emptied = await RunAsync(client, buyer.Token, SellersQuery, item);
        Assert.Single(emptied.GetProperty("tradeRouteSellers").EnumerateArray().ToList());

        // A demolished building sells and receives nothing.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Buildings.SingleAsync(b => b.Id == seller.Buildings[0])).DestroyedAtUtc = DateTime.UtcNow;
            (await db.Buildings.SingleAsync(b => b.Id == destinationId)).DestroyedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        // Goods on their way to it come back instead of being paid for.
        await TickUntilArrivedAsync(factory, seller.CompanyId);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var arrived = await db.InterCityTradeRoutes.AsNoTracking().SingleAsync(r => r.CompanyId == seller.CompanyId);
            Assert.Equal(TradeRouteStatus.Failed, arrived.Status);
        }

        var demolished = await RunAsync(client, buyer.Token, "{ myTradeRouteSources { unitId } }");
        Assert.DoesNotContain(demolished.GetProperty("myTradeRouteSources").EnumerateArray().ToList(),
            s => s.GetProperty("unitId").GetGuid() == seller.SalesUnitId);
        var gone = await RunAsync(client, seller.Token, DestinationsQuery, destinations);
        Assert.DoesNotContain(Destinations(gone), d => d.GetProperty("buildingId").GetGuid() == destinationId);
    }

    [Fact]
    public async Task TradeRouteScreenQueries_RefuseStrangers()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 941);
        var (seller, buyer) = (world.Players[0], world.Players[1]);
        var sellers = new { b = seller.Buildings[0], r = world.ResourceTypeId };
        var destinations = new { u = seller.SalesUnitId, r = world.ResourceTypeId };

        foreach (var (query, variables) in new (string, object?)[]
        {
            (SellersQuery, sellers), (DestinationsQuery, destinations), ("{ myTradeRouteSources { unitId } }", null),
        })
        {
            var anonymous = await TestHelpers.ExecuteGraphQlAsync(client, query, variables);
            Assert.True(anonymous.TryGetProperty("errors", out _), query);
        }

        foreach (var (query, variables) in new (string, object)[] { (SellersQuery, sellers), (DestinationsQuery, destinations) })
        {
            var foreign = await TestHelpers.ExecuteGraphQlAsync(client, query, variables, buyer.Token);
            Assert.True(foreign.TryGetProperty("errors", out _), query);
            await RunAsync(client, seller.Token, query, variables);
        }

        var theirs = await RunAsync(client, buyer.Token, "{ myTradeRouteSources { unitId } }");
        Assert.DoesNotContain(theirs.GetProperty("myTradeRouteSources").EnumerateArray().ToList(),
            s => s.GetProperty("unitId").GetGuid() == seller.SalesUnitId);
    }

    private static async Task SetSuspendedAsync(ApiWebApplicationFactory factory, Guid buildingId, bool suspended)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.Buildings.SingleAsync(b => b.Id == buildingId)).IsSuspendedForFunds = suspended;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task TwoRoutesForTheSameStock_ShipItOnce()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 942);
        var seller = world.Players[0];
        var (destinationId, unitId) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var home = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == seller.Buildings[0]);
            var abroad = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.Id != home.CityId);
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = seller.CompanyId, CityId = abroad.Id, Type = BuildingType.Factory, Name = "Own abroad",
                Latitude = abroad.Latitude, Longitude = abroad.Longitude, BuiltAtUtc = DateTime.UtcNow,
            });
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = unitId, BuildingId = destinationId, UnitType = UnitType.Purchase, ResourceTypeId = world.ResourceTypeId, Level = 1,
            });
            // One unit in stock, so that only one of the requests can have it (and the destination has room for all).
            (await db.Inventories.SingleAsync(i => i.BuildingUnitId == seller.SalesUnitId)).Quantity = 1m;
            await db.SaveChangesAsync();
        }

        var variables = new
        {
            input = new
            {
                companyId = seller.CompanyId, sourceBuildingId = seller.Buildings[0], sourceBuildingUnitId = seller.SalesUnitId,
                destinationBuildingId = destinationId, destinationBuildingUnitId = unitId,
                resourceTypeId = world.ResourceTypeId, quantity = 1m, pricePerUnit = 0m,
            },
        };
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunAsync(client, seller.Token,
            "mutation($input: CreateTradeRouteInput!) { createTradeRoute(input: $input) { isSuccess } }", variables)));

        Assert.Single(results, r => r.GetProperty("createTradeRoute").GetProperty("isSuccess").GetBoolean());

        var fine = await RunAsync(client, seller.Token,
            "mutation($input: CreateTradeRouteInput!) { createTradeRoute(input: $input) { errorCode } }",
            new
            {
                input = new
                {
                    companyId = seller.CompanyId, sourceBuildingId = seller.Buildings[0], sourceBuildingUnitId = seller.SalesUnitId,
                    destinationBuildingId = destinationId, destinationBuildingUnitId = unitId,
                    resourceTypeId = world.ResourceTypeId, quantity = 0.00005m, pricePerUnit = 0m,
                },
            });
        Assert.NotNull(fine.GetProperty("createTradeRoute").GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task ARouteEstimate_NeedsSignIn()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var id = Guid.NewGuid();

        var anonymous = await TestHelpers.ExecuteGraphQlAsync(
            client, "query($a: UUID!) { estimateTradeRoute(sourceBuildingId: $a, destinationBuildingId: $a, quantity: 1) { transitTicks } }", new { a = id });

        Assert.Contains("not authorized", anonymous.GetProperty("errors").GetRawText());
    }

    private static async Task<string?> PreviewBlockReasonAsync(HttpClient client, string token, Guid unitId)
    {
        var data = await RunAsync(client, token,
            "query($u: UUID!) { procurementPreview(buildingUnitId: $u) { blockReason } }", new { u = unitId });
        return data.GetProperty("procurementPreview").GetProperty("blockReason").GetString();
    }

    private static async Task SetMaxPriceAsync(ApiWebApplicationFactory factory, Guid unitId, decimal? maxPrice)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.BuildingUnits.SingleAsync(u => u.Id == unitId)).MaxPrice = maxPrice;
        await db.SaveChangesAsync();
    }

    private static async Task SetMinQualityAsync(ApiWebApplicationFactory factory, Guid unitId, decimal? minQuality)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.BuildingUnits.SingleAsync(u => u.Id == unitId)).MinQuality = minQuality;
        await db.SaveChangesAsync();
    }

    private static async Task TickUntilArrivedAsync(ApiWebApplicationFactory factory, Guid companyId)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                if (!await db.InterCityTradeRoutes.AnyAsync(r => r.CompanyId == companyId && r.Status == TradeRouteStatus.InTransit))
                    return;
            }

            await TickAsync(factory);
        }
    }

    private static List<JsonElement> Destinations(JsonElement data)
        => data.GetProperty("tradeRouteDestinations").EnumerateArray().ToList();

    private static async Task<long> CurrentTickAsync(ApiWebApplicationFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().GameStates.AsNoTracking().SingleAsync()).CurrentTick;
    }
}
