using System.Text.Json;
using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Engine.Phases;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Api.Tests;

/// <summary>
/// Money that must not be spendable (the stock-sale tax reserve) and money movements that must leave a
/// record or no leftovers (company dividends, account purge).
/// </summary>
public sealed class PersonalMoneyGuardTests : IAsyncLifetime
{
    private readonly ApiWebApplicationFactory _factory = new();
    private HttpClient _client = null!;

    public Task InitializeAsync()
    {
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task BuyShares_WithMoneyReservedForTax_IsRejected_UntilTheReserveIsSmaller()
    {
        var buyer = await SeedAsync();
        var issuer = await SeedAsync();
        await SetReserveAsync(buyer.PlayerId, 200_000m); // the whole starting wallet

        var input = new { input = new { companyId = issuer.CompanyId, shareCount = 1m, tradeAccountType = "PERSON" } };
        const string mutation = "mutation($input: BuySharesInput!) { buyShares(input: $input) { companyId } }";
        var blocked = await ExecuteAsync(buyer.Token, mutation, input);
        Assert.Equal("INSUFFICIENT_PERSONAL_FUNDS", ErrorCode(blocked));

        await SetReserveAsync(buyer.PlayerId, 0m);
        var allowed = await ExecuteAsync(buyer.Token, mutation, input);
        Assert.False(allowed.TryGetProperty("errors", out var errors), $"Unexpected: {errors}");
    }

    [Fact]
    public void SpendableBalance_HoldsBackTheReserveOnlyOnThePlayersOwnUsdWallet()
    {
        var player = new Player { Id = Guid.NewGuid(), PersonalTaxReserve = 30m };
        BankAccount Account(string currency, Guid? playerId, Guid? companyId) =>
            new() { CurrencyCode = currency, PlayerId = playerId, CompanyId = companyId, Balance = 100m };

        Assert.Equal(70m, PersonalBankAccountService.GetSpendableBalance(player, Account("USD", player.Id, null)));
        Assert.Equal(100m, PersonalBankAccountService.GetSpendableBalance(player, Account("EUR", player.Id, null)));
        Assert.Equal(100m, PersonalBankAccountService.GetSpendableBalance(player, Account("USD", null, Guid.NewGuid())));
    }

    [Fact]
    public async Task DividendPhase_WritesABankStatementRowForACompanyShareholder()
    {
        var issuer = await SeedAsync();
        var holder = await SeedAsync();

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var state = await db.GameStates.FirstAsync();
        state.TaxCycleTicks = 100;
        state.CurrentTick = 99; // the processor advances to the year boundary
        var company = await db.Companies.FirstAsync(c => c.Id == issuer.CompanyId);
        company.TotalSharesIssued = 100m;
        company.DividendPayoutRatio = 0.5m;
        db.Shareholdings.Add(new Shareholding { Id = Guid.NewGuid(), CompanyId = company.Id, OwnerCompanyId = holder.CompanyId, ShareCount = 40m });
        db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, BankAccountId = issuer.TreasuryId,
            Category = LedgerCategory.Revenue, Description = "sales", Amount = 10_000m, RecordedAtTick = 10,
        });
        await db.SaveChangesAsync();
        var before = await db.BankAccounts.Where(a => a.CompanyId == holder.CompanyId).SumAsync(a => a.Balance);

        await new TickProcessor(db, [new DividendPhase()], new NullLogger<TickProcessor>()).ProcessTickAsync();

        var received = await db.BankAccounts.AsNoTracking().Where(a => a.CompanyId == holder.CompanyId).SumAsync(a => a.Balance) - before;
        Assert.True(received > 0m, "No dividend was paid.");
        var row = await db.LedgerEntries.AsNoTracking()
            .SingleAsync(e => e.CompanyId == holder.CompanyId && e.Category == LedgerCategory.Dividend);
        Assert.Equal(received, row.Amount);
        Assert.NotNull(row.BankAccountId);
        var paid = await db.LedgerEntries.AsNoTracking()
            .SingleAsync(e => e.CompanyId == issuer.CompanyId && e.Category == LedgerCategory.Dividend);
        Assert.True(paid.Amount < 0m);
        Assert.Equal(issuer.TreasuryId, paid.BankAccountId);
    }

    [Fact]
    public async Task ForexAccountLists_ReportSpendableBalanceWithoutTheTaxReserve()
    {
        var player = await SeedAsync();
        await SetReserveAsync(player.PlayerId, 30_000m);

        var result = await ExecuteAsync(player.Token,
            "{ myBankAccounts { ownerType currencyCode balance spendableBalance } playerCurrencyBalances { currencyCode balance spendableBalance } }",
            new { });

        var data = result.GetProperty("data");
        // The balance list's "EUR" row is the USD wallet too, so it holds the reserve back as well.
        var walletRow = data.GetProperty("playerCurrencyBalances").EnumerateArray().First(a => a.GetProperty("currencyCode").GetString() == "EUR");
        Assert.Equal(walletRow.GetProperty("balance").GetDecimal() - 30_000m, walletRow.GetProperty("spendableBalance").GetDecimal());
        foreach (var list in new[] { "myBankAccounts", "playerCurrencyBalances" })
        {
            var wallet = data.GetProperty(list).EnumerateArray().Single(a => a.GetProperty("currencyCode").GetString() == "USD"
                && (!a.TryGetProperty("ownerType", out var owner) || owner.GetString() == "PERSON"));
            Assert.Equal(wallet.GetProperty("balance").GetDecimal() - 30_000m, wallet.GetProperty("spendableBalance").GetDecimal());
        }
    }

    [Fact]
    public async Task Purge_RemovesThePlayersAccountsAndReleasesOnlyCountedDeposits()
    {
        var owner = await SeedAsync();
        var victim = await SeedAsync();

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var bank = await db.Buildings.FirstAsync(b => b.Id == owner.BankId);
        var personalDeposit = NewAccount("EUR", 250m);
        personalDeposit.PlayerId = victim.PlayerId;
        personalDeposit.BankBuildingId = bank.Id;
        personalDeposit.DepositedAtTick = 1;
        db.BankAccounts.Add(personalDeposit);
        bank.TotalDeposits = 5_000m;
        await db.SaveChangesAsync();
        var email = await db.Players.Where(p => p.Id == victim.PlayerId).Select(p => p.Email).SingleAsync();

        // Only the company deposit was counted when it was opened; money in the personal account never was.
        var companyDeposit = NewAccount("USD", 100m);
        companyDeposit.CompanyId = victim.CompanyId;
        companyDeposit.BankBuildingId = bank.Id;
        companyDeposit.DepositedAtTick = 1;
        db.BankAccounts.Add(companyDeposit);
        await db.SaveChangesAsync();

        await new PlayerAccountPurgeService(db).PurgeAsync(email, CancellationToken.None);

        Assert.False(await db.BankAccounts.AsNoTracking().AnyAsync(a => a.PlayerId == victim.PlayerId));
        Assert.Equal(4_900m, (await db.Buildings.AsNoTracking().FirstAsync(b => b.Id == bank.Id)).TotalDeposits);
    }

    private sealed record Seeded(string Token, Guid PlayerId, Guid CompanyId, Guid TreasuryId, Guid BankId);

    /// <summary>A player in company context with a treasury account and a bank building.</summary>
    private async Task<Seeded> SeedAsync()
    {
        var register = await TestHelpers.ExecuteGraphQlAsync(
            _client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"guard-{Guid.NewGuid():N}@example.com", displayName = "Guard", password = "TestPass123!" } });
        var payload = register.GetProperty("data").GetProperty("register");
        var token = payload.GetProperty("token").GetString()!;
        var playerId = payload.GetProperty("player").GetProperty("id").GetGuid();

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var city = await db.Cities.OrderBy(c => c.Name).FirstAsync();
        var company = new Company { Id = Guid.NewGuid(), PlayerId = playerId, Name = $"Guard {playerId:N}", FoundedAtUtc = DateTime.UtcNow };
        var bank = new Building
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.Bank, Name = "Guard Bank",
            Latitude = city.Latitude, Longitude = city.Longitude, BuiltAtUtc = DateTime.UtcNow,
        };
        var treasury = NewAccount("USD", 50_000m);
        treasury.CompanyId = company.Id;
        db.Companies.Add(company);
        db.Buildings.Add(bank);
        db.BankAccounts.Add(treasury);
        var player = await db.Players.FirstAsync(p => p.Id == playerId);
        player.ActiveAccountType = AccountContextType.Company;
        player.ActiveCompanyId = company.Id;
        await db.SaveChangesAsync();
        return new Seeded(token, playerId, company.Id, treasury.Id, bank.Id);
    }

    private static BankAccount NewAccount(string currency, decimal balance) => new()
    {
        Id = Guid.NewGuid(),
        CurrencyCode = currency,
        Balance = balance,
        AccountNumber = string.Concat(Enumerable.Range(0, 16).Select(_ => Random.Shared.Next(10))),
        CreatedAtUtc = DateTime.UtcNow,
    };

    private Task<JsonElement> ExecuteAsync(string token, string query, object variables)
        => TestHelpers.ExecuteGraphQlAsync(_client, query, variables, token);

    private static string? ErrorCode(JsonElement result)
        => result.TryGetProperty("errors", out var errors)
            ? errors[0].GetProperty("extensions").GetProperty("code").GetString()
            : null;

    private async Task SetReserveAsync(Guid playerId, decimal reserve)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var player = await db.Players.FirstAsync(p => p.Id == playerId);
        player.PersonalTaxReserve = reserve;
        await db.SaveChangesAsync();
    }
}
