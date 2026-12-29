using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed class MoneyLooseEndTests
{
    private static BankAccount Account(Guid companyId, string currency, decimal balance, DateTime? closedAtUtc = null)
        => new()
        {
            Id = Guid.NewGuid(), CompanyId = companyId, CurrencyCode = currency, Balance = balance, ClosedAtUtc = closedAtUtc,
            AccountNumber = Random.Shared.NextInt64(1_000_000_000_000_000L, 9_999_999_999_999_999L).ToString(),
        };

    [Fact]
    public async Task ABuyOrderOnAClosedAccount_ReturnsItsReserve()
    {
        await using var factory = new ApiWebApplicationFactory();
        _ = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var company = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Listed", TotalSharesIssued = 1000 };
        var buyer = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Buyer" };
        db.Companies.AddRange(company, buyer);
        var closed = Account(buyer.Id, "USD", 0m, DateTime.UtcNow);
        var open = Account(buyer.Id, "USD", 10m);
        db.BankAccounts.AddRange(closed, open);
        LimitOrder Order(string side, Guid settlement, decimal reserve) => new()
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, StockSymbol = "LST", Side = side, LimitPrice = 5m, Quantity = 10,
            OwnerCompanyId = buyer.Id, SettlementBankAccountId = settlement, ReservedCashRemaining = reserve,
        };
        var buy = Order(LimitOrderSide.Buy, closed.Id, 50m);
        db.LimitOrders.AddRange(buy, Order(LimitOrderSide.Sell, open.Id, 0m));
        await db.SaveChangesAsync();

        await StockLimitOrderMatchingService.MatchForCompanyAsync(db, company.Id, 1);
        await db.SaveChangesAsync();

        Assert.Equal(LimitOrderStatus.Cancelled, buy.Status);
        Assert.Equal(0m, buy.ReservedCashRemaining);
        Assert.Equal(60m, open.Balance);
        Assert.Equal(0m, closed.Balance);
        Assert.Equal(open.Id, buy.SettlementBankAccountId);
        Assert.Equal(50m, (await db.LedgerEntries.SingleAsync(e => e.CompanyId == buyer.Id && e.BankAccountId == open.Id)).Amount);
    }

    [Fact]
    public async Task FundingBalance_IsOneAccountOfTheCityCurrency_NotASum()
    {
        await using var factory = new ApiWebApplicationFactory();
        _ = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var companyId = Guid.NewGuid();
        db.BankAccounts.AddRange(Account(companyId, "EUR", 0m), Account(companyId, "CZK", 5_000m));
        await db.SaveChangesAsync();

        Assert.Equal(0m, await CompanyBankingService.GetFundingBalanceAsync(db, companyId, "EUR"));
        // A company with no account in the currency still pays from the one the tick would take.
        Assert.Equal(5_000m, await CompanyBankingService.GetFundingBalanceAsync(db, companyId, "USD"));
    }

    [Fact]
    public async Task CreateCompany_GrantsMoneyOnce_AndRefusesAFurtherCompany()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var registered = await TestHelpers.ExecuteGraphQlAsync(
            client, "mutation($i: RegisterInput!) { register(input: $i) { token player { id } } }",
            new { i = new { email = $"grant-{Guid.NewGuid():N}@test.com", displayName = "Grantee", password = "TestPass123!" } });
        var session = registered.GetProperty("data").GetProperty("register");
        var token = session.GetProperty("token").GetString()!;
        var playerId = session.GetProperty("player").GetProperty("id").GetGuid();
        const string create = "mutation { createCompany(input: { name: \"Granted Co\" }) { id } }";

        var race = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => TestHelpers.ExecuteGraphQlAsync(client, create, null, token)));
        Assert.Single(race, result => !result.TryGetProperty("errors", out _));
        Assert.Contains("COMPANY_ALREADY_EXISTS", (await TestHelpers.ExecuteGraphQlAsync(client, create, null, token)).GetRawText());

        // With every company gone, the next one is paid for from the wallet.
        async Task<decimal> LoseCompaniesAsync(decimal wallet)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Companies.RemoveRange(await db.Companies.Where(c => c.PlayerId == playerId).ToListAsync());
            var account = await PersonalBankAccountService.EnsureTrackedAccountAsync(db, playerId, "USD");
            var before = account.Balance;
            account.Balance = wallet;
            await db.SaveChangesAsync();
            return before;
        }

        // Once, an empty wallet is topped up to the minimum.
        await LoseCompaniesAsync(0m);
        var broke = await TestHelpers.ExecuteGraphQlAsync(client, create, null, token);
        Assert.False(broke.TryGetProperty("errors", out var brokeErrors), brokeErrors.ToString());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.InRange(await db.BankAccounts.Where(a => a.CompanyId != null
                && db.Companies.Any(c => c.Id == a.CompanyId && c.PlayerId == playerId)).SumAsync(a => a.Balance), 30_000m, 60_000m);
            // A company owner from before the grant was recorded is marked at startup, as of that company's founding.
            var player = await db.Players.SingleAsync(p => p.Id == playerId);
            player.OnboardingCompletedAtUtc = null;
            var founded = await db.Companies.Where(c => c.PlayerId == playerId).Select(c => c.FoundedAtUtc).SingleAsync();
            await db.SaveChangesAsync();
            await AppDbInitializer.MarkStarterGrantsUsedAsync(db);
            Assert.Equal(founded, player.OnboardingCompletedAtUtc);
        }

        await LoseCompaniesAsync(10_000m);
        Assert.Contains("INSUFFICIENT_PERSONAL_FUNDS", (await TestHelpers.ExecuteGraphQlAsync(client, create, null, token)).GetRawText());
        await LoseCompaniesAsync(250_000m);
        var again = await TestHelpers.ExecuteGraphQlAsync(client, create, null, token);
        Assert.False(again.TryGetProperty("errors", out var errors), errors.ToString());

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var companyId = again.GetProperty("data").GetProperty("createCompany").GetProperty("id").GetGuid();
        Assert.Equal(50_000m, await after.BankAccounts.Where(a => a.PlayerId == playerId).SumAsync(a => a.Balance));
        var funded = await after.BankAccounts.Where(a => a.CompanyId == companyId).SumAsync(a => a.Balance);
        Assert.InRange(funded, 1m, 400_000m);
    }

    [Fact]
    public async Task SimultaneousFoundingRequests_FoundOneCompany()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var registered = await TestHelpers.ExecuteGraphQlAsync(
            client, "mutation($i: RegisterInput!) { register(input: $i) { token player { id } } }",
            new { i = new { email = $"found-{Guid.NewGuid():N}@test.com", displayName = "Founder", password = "TestPass123!" } });
        var session = registered.GetProperty("data").GetProperty("register");
        var token = session.GetProperty("token").GetString()!;
        var playerId = session.GetProperty("player").GetProperty("id").GetGuid();
        Guid cityId, lotId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            cityId = (await db.Cities.SingleAsync(c => c.Name == "Bratislava")).Id;
            lotId = (await db.BuildingLots.OrderBy(l => l.Price)
                .FirstAsync(l => l.CityId == cityId && l.OwnerCompanyId == null && l.SuitableTypes.Contains("FACTORY"))).Id;
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: StartOnboardingCompanyInput!) { startOnboardingCompany(input: $input) { company { id } } }",
            new { input = new { industry = "FURNITURE", cityId, ipoRaiseTarget = 400_000, companyName = $"Race {i}", factoryLotId = lotId } },
            token)));

        Assert.Single(results, result => !result.TryGetProperty("errors", out _));
        var repeated = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: OnboardingInput!) { completeOnboarding(input: $input) { company { id } } }",
            new { input = new { industry = "FURNITURE", cityId, productTypeId = Guid.NewGuid(), companyName = "Again" } },
            token);
        Assert.Contains("ONBOARDING_ALREADY_COMPLETED", repeated.GetRawText());
        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await after.Companies.CountAsync(c => c.PlayerId == playerId));
        var wallet = await after.BankAccounts.Where(a => a.PlayerId == playerId).SumAsync(a => a.Balance);
        Assert.Equal(0m, wallet);
    }
}
