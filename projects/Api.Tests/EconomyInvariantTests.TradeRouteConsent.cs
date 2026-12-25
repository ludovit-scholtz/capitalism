using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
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
                MaxPrice = 10m, Level = 1,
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
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var destination = await db.BuildingUnits.FirstAsync(u => u.BuildingId == buyer.Buildings[0] && u.UnitType == UnitType.Purchase);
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
        Assert.Equal(TradeRouteStatus.Failed, (await after.InterCityTradeRoutes.AsNoTracking().SingleAsync(r => r.Id == routeId)).Status);
        Assert.False(await after.LedgerEntries.AnyAsync(e => e.Category == LedgerCategory.PurchasingCost && e.Amount == -1_000_000m));
    }

    [Fact]
    public void OwnBuildings_TakeAnyPriceOfZeroOrMore_AndAVendorLockKeepsOthersOut()
    {
        var (owner, other, company) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var unit = new BuildingUnit { UnitType = UnitType.Purchase };

        Assert.True(TradeRouteTerms.BuyerAccepts(unit, owner, company, owner, Guid.NewGuid(), null, 0m));
        Assert.False(TradeRouteTerms.BuyerAccepts(unit, owner, company, owner, Guid.NewGuid(), null, -1m));
        (unit.ResourceTypeId, unit.MaxPrice, unit.VendorLockCompanyId) = (Guid.NewGuid(), 5m, Guid.NewGuid());
        Assert.False(TradeRouteTerms.BuyerAccepts(unit, owner, company, other, unit.ResourceTypeId, null, 5m));
        unit.VendorLockCompanyId = company;
        Assert.True(TradeRouteTerms.BuyerAccepts(unit, owner, company, other, unit.ResourceTypeId, null, 5m));
    }
}
