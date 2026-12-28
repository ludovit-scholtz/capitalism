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
    public async Task APerson_CannotOpenADeposit()
    {
        var (token, _, bankId) = await SeedAsync();

        var opened = await OpenAsync(token, bankId);

        Assert.Equal("PERSONAL_DEPOSIT_NOT_SUPPORTED", ErrorCode(opened));
    }

    [Fact]
    public async Task AnOldPersonalDeposit_IsMovedToTheWalletAndClosedAtStartup()
    {
        var (token, playerId, bankId) = await SeedAsync();
        var depositId = await AddOldDepositAsync(playerId, bankId, 500m);
        var orderId = Guid.NewGuid();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.LimitOrders.Add(new LimitOrder
        {
            Id = orderId, CompanyId = (await db.Companies.SingleAsync(c => c.Name == "Saver Bank Co")).Id, Side = LimitOrderSide.Buy,
            OwnerPlayerId = playerId, SettlementBankAccountId = depositId, Quantity = 1, LimitPrice = 1m,
        });
        await db.SaveChangesAsync();

        await AppDbInitializer.RetirePersonalDepositsAsync(db);
        await AppDbInitializer.RetirePersonalDepositsAsync(db);

        var accounts = await db.BankAccounts.AsNoTracking().Where(a => a.PlayerId == playerId && a.CurrencyCode == "EUR").ToListAsync();
        var wallet = accounts.Single(a => a.BankBuildingId == null);
        var deposit = accounts.Single(a => a.Id == depositId);
        Assert.Equal(500m, wallet.Balance);
        Assert.Equal(0m, deposit.Balance);
        Assert.NotNull(deposit.ClosedAtUtc);
        Assert.Equal(wallet.Id, (await db.LimitOrders.AsNoTracking().SingleAsync(o => o.Id == orderId)).SettlementBankAccountId);

        var list = await ExecuteAsync(token, "{ playerCurrencyBalances { currencyCode balance } }", new { });
        var rows = list.GetProperty("data").GetProperty("playerCurrencyBalances").EnumerateArray().ToList();
        Assert.Equal(500m, rows.Single(r => r.GetProperty("currencyCode").GetString() == "EUR").GetProperty("balance").GetDecimal());
    }

    private static string? ErrorCode(JsonElement result)
        => result.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString();

    private Task<JsonElement> OpenAsync(string token, Guid bankId)
        => ExecuteAsync(token,
            "mutation($input: OpenBankAccountInput!) { openBankAccount(input: $input) { id } }",
            new { input = new { bankBuildingId = bankId, amount = 0m, depositorCompanyId = (Guid?)null } });

    /// <summary>A personal deposit as earlier versions opened them.</summary>
    private async Task<Guid> AddOldDepositAsync(Guid playerId, Guid bankId, decimal balance)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var deposit = new BankAccount
        {
            Id = Guid.NewGuid(), PlayerId = playerId, BankBuildingId = bankId, CurrencyCode = "EUR", Balance = balance,
            AccountNumber = "6666666666666666", DepositedAtTick = 1, CreatedAtUtc = DateTime.UtcNow,
        };
        db.BankAccounts.Add(deposit);
        await db.SaveChangesAsync();
        return deposit.Id;
    }

    /// <summary>A new player and an open bank in Bratislava.</summary>
    private async Task<(string Token, Guid PlayerId, Guid BankId)> SeedAsync()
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

        return (token, playerId, bankId);
    }

    private Task<JsonElement> ExecuteAsync(string token, string query, object variables)
        => TestHelpers.ExecuteGraphQlAsync(_client, query, variables, token);
}
