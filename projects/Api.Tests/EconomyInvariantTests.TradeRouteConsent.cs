using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Types;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    [Theory]
    [InlineData(-1.0, "INVALID_PRICE")]
    [InlineData(11.0, "BUYER_NOT_ORDERING")]
    [InlineData(10.0, null)]
    public async Task ATradeRoute_ChargesAnotherPlayerOnlyForWhatItOrdered(double price, string? expectedError)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 921);
        var (seller, buyer) = (world.Players[0], world.Players[1]);
        var (destinationId, unitId) = (Guid.NewGuid(), Guid.NewGuid());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var home = (await db.Buildings.SingleAsync(b => b.Id == seller.Buildings[0])).CityId;
            var abroad = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.Id != home);
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = buyer.CompanyId, CityId = abroad.Id, Type = BuildingType.Factory, Name = "Abroad",
                Latitude = abroad.Latitude, Longitude = abroad.Longitude, BuiltAtUtc = DateTime.UtcNow,
            });
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = unitId, BuildingId = destinationId, UnitType = UnitType.Purchase, ResourceTypeId = world.ResourceTypeId,
                MaxPrice = 10m, VendorLockCompanyId = seller.CompanyId, Level = 1,
            });
            await db.SaveChangesAsync();
        }

        var result = await RunAsync(client, seller.Token,
            "mutation($input: CreateTradeRouteInput!) { createTradeRoute(input: $input) { isSuccess errorCode } }",
            new
            {
                input = new
                {
                    companyId = seller.CompanyId, sourceBuildingId = seller.Buildings[0], sourceBuildingUnitId = seller.SalesUnitId,
                    destinationBuildingId = destinationId, destinationBuildingUnitId = unitId,
                    resourceTypeId = world.ResourceTypeId, quantity = 1m, pricePerUnit = (decimal)price,
                },
            });

        Assert.Equal(expectedError, result.GetProperty("createTradeRoute").GetProperty("errorCode").GetString());
    }

    /// <summary>A route already under way is checked again: the goods go back and no money moves.</summary>
    [Fact]
    public async Task AnArrivingRoute_NobodyOrdered_ReturnsTheGoods()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 922);
        var (seller, buyer) = (world.Players[0], world.Players[1]);
        var routeId = Guid.NewGuid();
        decimal stockBefore;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var destination = await db.BuildingUnits.FirstAsync(u => u.BuildingId == buyer.Buildings[0] && u.UnitType == UnitType.Purchase);
            stockBefore = await db.Inventories.Where(i => i.BuildingUnitId == seller.SalesUnitId).SumAsync(i => i.Quantity);
            db.InterCityTradeRoutes.Add(new InterCityTradeRoute
            {
                Id = routeId, CompanyId = seller.CompanyId, SourceBuildingId = seller.Buildings[0],
                SourceBuildingUnitId = seller.SalesUnitId, DestinationBuildingId = buyer.Buildings[0],
                DestinationBuildingUnitId = destination.Id, ResourceTypeId = world.ResourceTypeId, Quantity = 10m,
                PricePerUnit = 100_000m, Status = TradeRouteStatus.InTransit,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var route = await after.InterCityTradeRoutes.AsNoTracking().SingleAsync(r => r.Id == routeId);
        Assert.Equal(TradeRouteStatus.Failed, route.Status);
        Assert.Equal("The buyer no longer orders this item at this price.", route.FailureReason);
        Assert.Equal(stockBefore + 10m, await after.Inventories.Where(i => i.BuildingUnitId == seller.SalesUnitId).SumAsync(i => i.Quantity));
        Assert.False(await after.LedgerEntries.AnyAsync(e => e.Description.StartsWith("Inter-city")));
    }

    /// <summary>The buyer ordered, but has no money in the price's currency: nothing is delivered on credit.</summary>
    [Fact]
    public async Task AnArrivingRoute_TheBuyerCannotPay_ReturnsTheGoods()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 923);
        var (seller, buyer) = (world.Players[0], world.Players[1]);
        var routeId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var destination = await db.BuildingUnits.FirstAsync(u => u.BuildingId == buyer.Buildings[0] && u.UnitType == UnitType.Purchase);
            (destination.ResourceTypeId, destination.ProductTypeId) = (world.ResourceTypeId, null);
            (destination.MaxPrice, destination.VendorLockCompanyId, destination.MinQuality) = (1_000_000_000m, seller.CompanyId, 0m);
            db.InterCityTradeRoutes.Add(new InterCityTradeRoute
            {
                Id = routeId, CompanyId = seller.CompanyId, SourceBuildingId = seller.Buildings[0],
                SourceBuildingUnitId = seller.SalesUnitId, DestinationBuildingId = buyer.Buildings[0],
                DestinationBuildingUnitId = destination.Id, ResourceTypeId = world.ResourceTypeId, Quantity = 1m,
                PricePerUnit = 1_000_000_000m, Status = TradeRouteStatus.InTransit,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var route = await verify.ServiceProvider.GetRequiredService<AppDbContext>()
            .InterCityTradeRoutes.AsNoTracking().SingleAsync(r => r.Id == routeId);
        Assert.Equal("The buyer cannot pay for this delivery.", route.FailureReason);
    }

    /// <summary>The buyer pays in the destination's currency; the seller receives what the forex market would give for it.</summary>
    [Fact]
    public async Task ARouteAcrossCurrencies_PaysTheSellerWhatForexWouldGive()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 924);
        var (seller, buyer) = (world.Players[0], world.Players[1]);
        var (destinationId, unitId) = (Guid.NewGuid(), Guid.NewGuid());
        string currency;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var abroad = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.CurrencyCode != world.CityCurrency);
            currency = abroad.CurrencyCode;
            db.Buildings.Add(new Building
            {
                Id = destinationId, CompanyId = buyer.CompanyId, CityId = abroad.Id, Type = BuildingType.Factory, Name = "Abroad",
                Latitude = abroad.Latitude, Longitude = abroad.Longitude, BuiltAtUtc = DateTime.UtcNow,
            });
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = unitId, BuildingId = destinationId, UnitType = UnitType.Purchase, ResourceTypeId = world.ResourceTypeId,
                MaxPrice = 1_000m, VendorLockCompanyId = seller.CompanyId, PurchaseSource = "LOCAL", Level = 1,
            });
            db.BankAccounts.Add(NewAccount(buyer.CompanyId, currency, 100_000m));
            db.InterCityTradeRoutes.Add(new InterCityTradeRoute
            {
                Id = Guid.NewGuid(), CompanyId = seller.CompanyId, SourceBuildingId = seller.Buildings[0],
                SourceBuildingUnitId = seller.SalesUnitId, DestinationBuildingId = destinationId,
                DestinationBuildingUnitId = unitId, ResourceTypeId = world.ResourceTypeId, Quantity = 10m,
                PricePerUnit = 1_000m, Status = TradeRouteStatus.InTransit,
            });
            await db.SaveChangesAsync();
        }

        var books = await ReadBooksAsync(factory);
        await TickAsync(factory);

        await AssertEachAccountMatchesItsRowsAsync(factory, books);
        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await after.LedgerEntries.AsNoTracking().Where(e => e.Description.StartsWith("Inter-city trade route")).ToListAsync();
        var paid = rows.Single(e => e.Category == LedgerCategory.PurchasingCost);
        var received = rows.Single(e => e.Category == LedgerCategory.Revenue);
        Assert.Equal(-10_000m, paid.Amount);
        // The delivered goods cost the buyer what was paid for them.
        Assert.Equal(10_000m, (await after.Inventories.AsNoTracking().SingleAsync(i => i.BuildingUnitId == unitId)).SourcingCostTotal);
        Assert.Equal(currency, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == paid.BankAccountId)).CurrencyCode);
        Assert.Equal(world.CityCurrency, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == received.BankAccountId)).CurrencyCode);
        var forex = 10_000m * 0.99m * await Query.ComputeForexRateAsync(after, currency, world.CityCurrency);
        Assert.InRange(received.Amount, forex - 0.02m, forex + 0.02m);
    }

    [Fact]
    public void ARevenueInAnotherCurrency_IsConvertedLessTheForexFee()
    {
        var rates = new Dictionary<string, decimal> { ["EUR"] = 1m, ["CZK"] = 25m };

        Assert.Equal(100m, TradeRouteTerms.SellerReceives(100m, "CZK", "CZK", rates));
        Assert.Equal(3.96m, TradeRouteTerms.SellerReceives(100m, "CZK", "EUR", rates));
    }

    [Fact]
    public void OwnBuildings_TakeAnyPriceOfZeroOrMore_AndAVendorLockKeepsOthersOut()
    {
        var (owner, other, company) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var unit = new BuildingUnit { UnitType = UnitType.Purchase };
        bool Accepts(Guid buyer, decimal price, decimal quality = 0.5m)
            => TradeRouteTerms.BuyerAccepts(unit, owner, company, buyer, unit.ResourceTypeId, null, price, quality);

        Assert.True(Accepts(owner, 0m));
        Assert.False(Accepts(owner, -1m));
        (unit.ResourceTypeId, unit.MaxPrice) = (Guid.NewGuid(), 5m);
        Assert.False(Accepts(other, 5m));
        unit.VendorLockCompanyId = company;
        Assert.True(Accepts(other, 5m));
        unit.UnitType = UnitType.Storage;
        Assert.False(Accepts(other, 5m));
        (unit.UnitType, unit.PurchaseSource) = (UnitType.Purchase, "EXCHANGE");
        Assert.False(Accepts(other, 5m));
        (unit.PurchaseSource, unit.MinQuality) = (null, 0.6m);
        Assert.False(Accepts(other, 5m));
    }
}
