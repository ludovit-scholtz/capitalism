using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// Cash, land and buildings of different currencies are converted before they are added up: the ledger shows the
    /// total in the company's currency, the rankings in USD.
    /// </summary>
    [Fact]
    public async Task TotalAssets_ConvertEveryPartBeforeAddingThem()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 962);
        var player = world.Players[1];
        await HoldAsync(factory, player.CompanyId, 1_000m, 25_000m);
        Dictionary<string, decimal> rates;
        decimal buildingValueEur;
        const decimal landPriceCzk = 500_000m;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Buildings.RemoveRange(await db.Buildings.Where(b => b.CompanyId == player.CompanyId).ToListAsync());
            foreach (var owned in await db.BuildingLots.Where(l => l.OwnerCompanyId == player.CompanyId).ToListAsync())
            {
                owned.OwnerCompanyId = null;
                owned.BuildingId = null;
            }

            var prague = await db.Cities.SingleAsync(c => c.Name == "Prague");
            var building = new Building
            {
                Id = Guid.NewGuid(), CompanyId = player.CompanyId, CityId = prague.Id, Type = BuildingType.Factory,
                Name = "Prague works", Level = 1,
            };
            db.Buildings.Add(building);
            db.BuildingLots.Add(new BuildingLot
            {
                Id = Guid.NewGuid(), CityId = prague.Id, Name = "Prague yard", District = "Holešovice",
                SuitableTypes = BuildingType.Factory.ToString(), BasePrice = landPriceCzk, Price = landPriceCzk,
                OwnerCompanyId = player.CompanyId, BuildingId = building.Id,
            });
            await db.SaveChangesAsync();
            rates = await CompanyMoney.LoadRatesAsync(db);
            buildingValueEur = WealthCalculator.GetBuildingValue(building);
        }

        var ledger = (await RunAsync(client, player.Token,
            "query($id: UUID!) { companyLedger(companyId: $id) { primaryCurrencyCode currentCash propertyValue buildingValue inventoryValue totalAssets } }",
            new { id = player.CompanyId })).GetProperty("companyLedger");

        Assert.Equal("CZK", ledger.GetProperty("primaryCurrencyCode").GetString());
        var cash = CompanyMoney.Convert(1_000m, "EUR", "CZK", rates) + 25_000m;
        var buildings = CompanyMoney.Convert(buildingValueEur, "EUR", "CZK", rates);
        Assert.True(buildings > buildingValueEur);
        Assert.InRange(ledger.GetProperty("currentCash").GetDecimal(), cash - 0.02m, cash + 0.02m);
        Assert.InRange(ledger.GetProperty("propertyValue").GetDecimal(), landPriceCzk - 0.02m, landPriceCzk + 0.02m);
        Assert.InRange(ledger.GetProperty("buildingValue").GetDecimal(), buildings - 0.02m, buildings + 0.02m);
        var total = cash + landPriceCzk + buildings + ledger.GetProperty("inventoryValue").GetDecimal();
        Assert.InRange(ledger.GetProperty("totalAssets").GetDecimal(), total - 0.05m, total + 0.05m);

        var ranking = (await RunAsync(client, player.Token, "{ companyRankings { companyId currencyCode totalWealthUsd } }", new { }))
            .GetProperty("companyRankings").EnumerateArray()
            .Single(row => row.GetProperty("companyId").GetGuid() == player.CompanyId);
        // The leaderboard counts cash, buildings and stock; land is left out of it.
        var totalUsd = CompanyMoney.ToUsd(total - landPriceCzk, "CZK", rates);
        Assert.InRange(ranking.GetProperty("totalWealthUsd").GetDecimal(), totalUsd - 1m, totalUsd + 1m);

        // The share price rests on the same converted parts, land included, in USD.
        var listing = (await RunAsync(client, player.Token, "{ stockExchangeListings { companyId sharePrice totalSharesIssued } }", new { }))
            .GetProperty("stockExchangeListings").EnumerateArray()
            .Single(row => row.GetProperty("companyId").GetGuid() == player.CompanyId);
        var sharePrice = CompanyMoney.ToUsd(total, "CZK", rates) / listing.GetProperty("totalSharesIssued").GetDecimal();
        Assert.InRange(listing.GetProperty("sharePrice").GetDecimal(), sharePrice - 0.001m, sharePrice + 0.001m);

        // Company cash is in the currency of its buildings, EUR once they are in two.
        async Task<(string Currency, decimal Cash)> CompanyCashAsync()
        {
            var row = (await RunAsync(client, player.Token, "{ myCompanies { id cash currencyCode } }", new { }))
                .GetProperty("myCompanies").EnumerateArray()
                .Single(company => company.GetProperty("id").GetGuid() == player.CompanyId);
            return (row.GetProperty("currencyCode").GetString()!, row.GetProperty("cash").GetDecimal());
        }

        var single = await CompanyCashAsync();
        Assert.Equal("CZK", single.Currency);
        Assert.InRange(single.Cash, cash - 0.02m, cash + 0.02m);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bratislava = await db.Cities.SingleAsync(c => c.Name == "Bratislava");
            db.Buildings.Add(new Building
            {
                Id = Guid.NewGuid(), CompanyId = player.CompanyId, CityId = bratislava.Id, Type = BuildingType.Factory,
                Name = "Bratislava works", Level = 1,
            });
            await db.SaveChangesAsync();
        }

        var both = await CompanyCashAsync();
        var cashEur = 1_000m + CompanyMoney.Convert(25_000m, "CZK", "EUR", rates);
        Assert.Equal("EUR", both.Currency);
        Assert.InRange(both.Cash, cashEur - 0.02m, cashEur + 0.02m);
    }
}
