using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>Placing a new bank costs the same base capital as opening a bought one: scaled to the city's currency.</summary>
public sealed class BankPlacementCostTests
{
    [Theory]
    [InlineData("Prague", 240_000_000, true)]
    [InlineData("Prague", 100_000_000, false)] // enough for the flat amount once charged, not for the real one
    [InlineData("Bratislava", 10_000_000, true)]
    public async Task PlacingABank_ChargesTheBaseCapitalOfTheCitysCurrency(string cityName, int capital, bool accepted)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var registered = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token } }",
            new { input = new { email = $"banker-{Guid.NewGuid():N}@example.com", displayName = "Banker", password = "TestPass123!" } });
        var token = registered.GetProperty("data").GetProperty("register").GetProperty("token").GetString()!;
        var me = await TestHelpers.ExecuteGraphQlAsync(client, "{ me { id } }", token: token);
        var playerId = me.GetProperty("data").GetProperty("me").GetProperty("id").GetGuid();
        const decimal otherCosts = 50_000_000m; // land and construction, well under the margin between the amounts

        Guid companyId, cityId, accountId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var city = await db.Cities.FirstAsync(c => c.Name == cityName);
            await LandService.EnsureMinimumAvailableLotsAsync(db, 0, [city.Id]);
            var company = new Company { Id = Guid.NewGuid(), PlayerId = playerId, Name = "Bank Co", FoundedAtUtc = DateTime.UtcNow };
            var account = new BankAccount
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CurrencyCode = city.CurrencyCode,
                Balance = capital + otherCosts, AccountNumber = "4242424242424242", CreatedAtUtc = DateTime.UtcNow,
            };
            db.AddRange(company, account);
            await db.SaveChangesAsync();
            (companyId, cityId, accountId) = (company.Id, city.Id, account.Id);
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: PlaceBuildingInput!) { placeBuilding(input: $input) { id } }",
            new { input = new { companyId, cityId, type = "BANK", name = "Placed Bank" } },
            token);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        if (!accepted)
        {
            // The margin for land and construction must not have covered the difference.
            Assert.Equal("INSUFFICIENT_FUNDS", result.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString());
            return;
        }

        Assert.False(result.TryGetProperty("errors", out var errors), errors.ToString());
        var bankId = result.GetProperty("data").GetProperty("placeBuilding").GetProperty("id").GetGuid();
        var bank = await after.Buildings.AsNoTracking().SingleAsync(b => b.Id == bankId);
        var baseDeposit = await after.BankAccounts.AsNoTracking().SingleAsync(a => a.BankBuildingId == bankId && a.IsBaseCapitalDeposit);
        var required = cityName == "Prague" ? 240_000_000m : 10_000_000m;
        Assert.Equal((required, required), (bank.TotalDeposits, baseDeposit.Balance));
        var left = await after.BankAccounts.AsNoTracking().Where(a => a.Id == accountId).Select(a => a.Balance).SingleAsync();
        Assert.InRange(left, 0m, capital + otherCosts - required);

        // Both sides of the base capital are on the statements.
        var rows = await after.LedgerEntries.AsNoTracking().Where(e => e.CompanyId == companyId).ToListAsync();
        Assert.Equal(-required, Assert.Single(rows, e => e.Category == LedgerCategory.DepositMade && e.BankAccountId == accountId).Amount);
        Assert.Equal(required, Assert.Single(rows, e => e.BankAccountId == baseDeposit.Id).Amount);
    }
}
