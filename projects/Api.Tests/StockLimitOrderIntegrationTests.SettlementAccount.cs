using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Api.Tests;

public sealed partial class StockLimitOrderIntegrationTests
{
    [Fact]
    public async Task PlaceLimitOrder_SettlesFromTheChosenAccount()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var ownerToken = await RegisterAndGetTokenAsync(client, $"pick-owner-{Guid.NewGuid():N}@test.com", "Owner");
        var companyId = await SeedPublicCompanyAsync(factory, await GetCurrentPlayerIdAsync(client, ownerToken), "Pick Corp");
        var token = await RegisterAndGetTokenAsync(client, $"pick-buyer-{Guid.NewGuid():N}@test.com", "Buyer");
        var buyerId = await GetCurrentPlayerIdAsync(client, token);
        var emptyId = await EnsureUsdSettlementAccountAsync(factory, buyerId, 0m);
        var fundedId = Guid.NewGuid();
        var foreignId = Guid.NewGuid();
        var depositId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.Add(new BankAccount
            {
                Id = fundedId, PlayerId = buyerId, AccountNumber = "4444000011112222", CurrencyCode = "USD", Balance = 1_000m,
            });
            db.BankAccounts.Add(new BankAccount
            {
                Id = foreignId, CompanyId = companyId, AccountNumber = "4444000011113333", CurrencyCode = "USD",
                Balance = 1_000m,
            });
            db.BankAccounts.Add(new BankAccount
            {
                Id = depositId, PlayerId = buyerId, BankBuildingId = Guid.NewGuid(), DepositedAtTick = 1,
                AccountNumber = "4444000011114444",
                CurrencyCode = "USD", Balance = 1_000m,
            });
            await db.SaveChangesAsync();
        }

        Task<System.Text.Json.JsonElement> PlaceAsync(Guid bankAccountId) => TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: PlaceLimitOrderInput!) { placeLimitOrder(input: $input) { status } }",
            new
            {
                input = new
                {
                    stockSymbol = $"CMP-{companyId:N}".ToUpperInvariant(), side = "BUY", limitPrice = 10m, quantity = 5,
                    bankAccountId,
                },
            },
            token);

        static string Code(System.Text.Json.JsonElement response) =>
            response.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString()!;

        // Someone else's account and a deposit are refused, and the player's own empty one cannot pay.
        Assert.Equal("FORBIDDEN", Code(await PlaceAsync(foreignId)));
        Assert.Equal("INVALID_SETTLEMENT_ACCOUNT", Code(await PlaceAsync(depositId)));
        Assert.Equal("INSUFFICIENT_FUNDS", Code(await PlaceAsync(emptyId)));
        Assert.False((await PlaceAsync(fundedId)).TryGetProperty("errors", out _));

        await using var verify = factory.Services.CreateAsyncScope();
        var accounts = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(950m, (await accounts.BankAccounts.SingleAsync(a => a.Id == fundedId)).Balance);
        Assert.Equal(1_000m, (await accounts.BankAccounts.SingleAsync(a => a.Id == foreignId)).Balance);
    }

    [Fact]
    public async Task PlaceLimitOrder_CompanyUsesItsAccountAtABankButNotItsDeposit()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var ownerToken = await RegisterAndGetTokenAsync(client, $"co-owner-{Guid.NewGuid():N}@test.com", "Owner");
        var listedId = await SeedPublicCompanyAsync(factory, await GetCurrentPlayerIdAsync(client, ownerToken), "Listed Co");
        var token = await RegisterAndGetTokenAsync(client, $"co-buyer-{Guid.NewGuid():N}@test.com", "Buyer");
        var companyId = await SeedPublicCompanyAsync(factory, await GetCurrentPlayerIdAsync(client, token), "Buyer Co");
        var operatingId = Guid.NewGuid();
        var baseCapitalId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.RemoveRange(db.BankAccounts.Where(a => a.CompanyId == companyId && a.CurrencyCode == "USD"));
            db.BankAccounts.Add(new BankAccount
            {
                Id = baseCapitalId, CompanyId = companyId, BankBuildingId = Guid.NewGuid(), IsBaseCapitalDeposit = true,
                DepositedAtTick = 1, AccountNumber = "4444000022221111", CurrencyCode = "USD", Balance = 1_000m,
                CreatedAtUtc = DateTime.UtcNow.AddDays(-2),
            });
            // How auto-created company accounts look: held at a government bank, but not a deposit.
            db.BankAccounts.Add(new BankAccount
            {
                Id = operatingId, CompanyId = companyId, BankBuildingId = Guid.NewGuid(),
                AccountNumber = "4444000022222222", CurrencyCode = "USD", Balance = 1_000m,
            });
            await db.SaveChangesAsync();
        }

        await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: SwitchAccountContextInput!) { switchAccountContext(input: $input) { activeAccountType } }",
            new { input = new { accountType = "COMPANY", companyId } },
            token);

        Task<System.Text.Json.JsonElement> PlaceAsync(Guid? bankAccountId) => TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: PlaceLimitOrderInput!) { placeLimitOrder(input: $input) { status } }",
            new
            {
                input = new
                {
                    stockSymbol = $"CMP-{listedId:N}".ToUpperInvariant(), side = "BUY", limitPrice = 10m, quantity = 5,
                    bankAccountId,
                },
            },
            token);

        var refused = await PlaceAsync(baseCapitalId);
        Assert.Equal("INVALID_SETTLEMENT_ACCOUNT", refused.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString());
        Assert.False((await PlaceAsync(operatingId)).TryGetProperty("errors", out _));
        // Sent without an account, the older deposit is passed over.
        Assert.False((await PlaceAsync(null)).TryGetProperty("errors", out _));

        await using var verify = factory.Services.CreateAsyncScope();
        var accounts = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(900m, (await accounts.BankAccounts.SingleAsync(a => a.Id == operatingId)).Balance);
        Assert.Equal(1_000m, (await accounts.BankAccounts.SingleAsync(a => a.Id == baseCapitalId)).Balance);
    }
}
