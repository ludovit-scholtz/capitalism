using System.Text.Json;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>A personal deposit at a bank is not the player's wallet in that currency.</summary>
public sealed class PersonalDepositTests : IAsyncLifetime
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
    public async Task OpeningADeposit_AlsoCreatesAWallet_AndOnlyTheWalletIsListed()
    {
        var (token, playerId, depositId) = await OpenDepositAsync();
        var walletId = await WalletIdAsync(playerId);
        await SetBalanceAsync(depositId, 500m);
        await SetBalanceAsync(walletId, 20m);

        var list = await ExecuteAsync(token, "{ playerCurrencyBalances { currencyCode balance } }", new { });

        var rows = list.GetProperty("data").GetProperty("playerCurrencyBalances").EnumerateArray().ToList();
        Assert.Equal(["USD", "EUR"], rows.Select(r => r.GetProperty("currencyCode").GetString()));
        Assert.Equal(20m, rows[1].GetProperty("balance").GetDecimal());
    }

    [Fact]
    public async Task Money_MovesOutOfADeposit_NeverIntoIt()
    {
        var (token, playerId, depositId) = await OpenDepositAsync();
        var walletId = await WalletIdAsync(playerId);
        await SetBalanceAsync(depositId, 500m);

        var outOf = await TransferAsync(token, depositId, walletId, 200m);
        var into = await TransferAsync(token, walletId, depositId, 50m);
        var swapped = await ExecuteAsync(token,
            "mutation($input: ExecuteForexSwapInput!) { executeForexSwap(input: $input) { toAmount } }",
            new { input = new { fromCurrencyCode = "USD", toCurrencyCode = "EUR", amount = 10m, toBankAccountId = depositId } });

        Assert.False(outOf.TryGetProperty("errors", out var errors), $"Unexpected: {errors}");
        Assert.Equal("DEPOSIT_TRANSFER_NOT_SUPPORTED", ErrorCode(into));
        Assert.Equal("DEPOSIT_TRANSFER_NOT_SUPPORTED", ErrorCode(swapped));
    }

    [Fact]
    public async Task ADepositOpenedWithoutAWallet_GetsOneHoldingItsMoneyAtStartup()
    {
        var (_, playerId, depositId) = await OpenDepositAsync();
        await SetBalanceAsync(depositId, 500m);
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.BankAccounts.Remove(await db.BankAccounts.SingleAsync(a => a.PlayerId == playerId && a.CurrencyCode == "EUR" && a.BankBuildingId == null));
        await db.SaveChangesAsync();

        await AppDbInitializer.EnsureWalletsForPersonalDepositsAsync(db);
        await AppDbInitializer.EnsureWalletsForPersonalDepositsAsync(db);

        var accounts = await db.BankAccounts.AsNoTracking().Where(a => a.PlayerId == playerId && a.CurrencyCode == "EUR").ToListAsync();
        Assert.Equal(500m, accounts.Single(a => a.BankBuildingId == null).Balance);
        Assert.Equal(0m, accounts.Single(a => a.Id == depositId).Balance);
    }

    private static string? ErrorCode(JsonElement result)
        => result.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString();

    private async Task<Guid> WalletIdAsync(Guid playerId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.BankAccounts.SingleAsync(a => a.PlayerId == playerId && a.CurrencyCode == "EUR" && a.BankBuildingId == null)).Id;
    }

    [Fact]
    public async Task ADeposit_CannotSettleStockTrades_AndItsStatementHasNoWalletHistory()
    {
        var (token, _, depositId) = await OpenDepositAsync();
        Guid issuerId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var deposit = await db.BankAccounts.SingleAsync(a => a.Id == depositId);
            deposit.CurrencyCode = "USD";
            deposit.Balance = 500m;
            issuerId = (await db.Companies.SingleAsync(c => c.Name == "Saver Bank Co")).Id;
            await db.SaveChangesAsync();
        }

        var trade = await ExecuteAsync(token,
            "mutation($input: BuySharesInput!) { buyShares(input: $input) { companyId } }",
            new { input = new { companyId = issuerId, shareCount = 1m, tradeAccountType = "PERSON", bankAccountId = depositId } });
        var statement = await ExecuteAsync(token,
            "query($accountId: UUID) { bankStatement(accountId: $accountId) { currentBalance rows { amount } } }",
            new { accountId = depositId });

        Assert.Equal("INVALID_SETTLEMENT_ACCOUNT", trade.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString());
        var result = statement.GetProperty("data").GetProperty("bankStatement");
        Assert.Equal(500m, result.GetProperty("currentBalance").GetDecimal());
        Assert.Equal(0, result.GetProperty("rows").GetArrayLength());
    }

    private Task<JsonElement> TransferAsync(string token, Guid from, Guid to, decimal amount)
        => ExecuteAsync(token,
            "mutation($input: TransferFundsInput!) { transferFunds(input: $input) { amount } }",
            new { input = new { fromBankAccountId = from, toBankAccountId = to, amount } });

    /// <summary>A new player with a zero-balance EUR deposit at an open bank in Bratislava.</summary>
    private async Task<(string Token, Guid PlayerId, Guid DepositId)> OpenDepositAsync()
    {
        var register = await TestHelpers.ExecuteGraphQlAsync(
            _client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"deposit-{Guid.NewGuid():N}@example.com", displayName = "Saver", password = "TestPass123!" } });
        var payload = register.GetProperty("data").GetProperty("register");
        var token = payload.GetProperty("token").GetString()!;
        var playerId = payload.GetProperty("player").GetProperty("id").GetGuid();

        Guid bankId;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");
            var owner = new Player { Id = Guid.NewGuid(), Email = $"bank-{Guid.NewGuid():N}@example.com", DisplayName = "Banker", PasswordHash = "hash" };
            var company = new Company { Id = Guid.NewGuid(), PlayerId = owner.Id, Name = "Saver Bank Co", FoundedAtUtc = DateTime.UtcNow };
            var bank = new Building
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.Bank, Name = "Saver Bank",
                Latitude = city.Latitude, Longitude = city.Longitude, BuiltAtUtc = DateTime.UtcNow, BaseCapitalDeposited = true,
                DepositInterestRatePercent = 3m,
            };
            db.AddRange(owner, company, bank);
            await db.SaveChangesAsync();
            bankId = bank.Id;
        }

        var opened = await ExecuteAsync(token,
            "mutation($input: OpenBankAccountInput!) { openBankAccount(input: $input) { id } }",
            new { input = new { bankBuildingId = bankId, amount = 0m, depositorCompanyId = (Guid?)null } });
        return (token, playerId, opened.GetProperty("data").GetProperty("openBankAccount").GetProperty("id").GetGuid());
    }

    private async Task SetBalanceAsync(Guid accountId, decimal balance)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        (await db.BankAccounts.SingleAsync(a => a.Id == accountId)).Balance = balance;
        await db.SaveChangesAsync();
    }

    private Task<JsonElement> ExecuteAsync(string token, string query, object variables)
        => TestHelpers.ExecuteGraphQlAsync(_client, query, variables, token);
}
