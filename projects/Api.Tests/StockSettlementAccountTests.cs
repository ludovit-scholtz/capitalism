using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>Share trades book USD on USD accounts that are no bank deposit (#770).</summary>
public sealed class StockSettlementAccountTests
{
    private static BankAccount Account(Guid company, string currency, decimal balance) => new()
    {
        Id = Guid.NewGuid(), CompanyId = company, CurrencyCode = currency, Balance = balance,
        AccountNumber = $"{Random.Shared.NextInt64(1_000_000_000_000_000L, 9_999_999_999_999_999L)}",
        CreatedAtUtc = DateTime.UtcNow,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ACompanyBuyingWithoutAnAccount_PaysFromItsUsdAccountOrNotAtAll(bool holdsUsd)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var registered = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = "trader@test.com", displayName = "Trader", password = "Password1!" } });
        var payload = registered.GetProperty("data").GetProperty("register");
        var (token, playerId) = (payload.GetProperty("token").GetString()!, payload.GetProperty("player").GetProperty("id").GetGuid());

        var buyer = new Company { Id = Guid.NewGuid(), PlayerId = playerId, Name = "Buyer", TotalSharesIssued = 10_000m };
        var target = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Listed", TotalSharesIssued = 10_000m };
        var euros = Account(buyer.Id, "EUR", 1_000_000m);
        var dollars = Account(buyer.Id, "USD", 1_000_000m);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Companies.AddRange(buyer, target);
            // Equity, so that the shares have a price.
            db.BankAccounts.AddRange(euros, Account(target.Id, "USD", 1_000_000m));
            if (holdsUsd)
            {
                db.BankAccounts.Add(dollars);
            }

            var player = await db.Players.SingleAsync(candidate => candidate.Id == playerId);
            (player.ActiveAccountType, player.ActiveCompanyId) = (AccountContextType.Company, buyer.Id);
            await db.SaveChangesAsync();
        }

        var bought = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: BuySharesInput!) { buyShares(input: $input) { totalValue } }",
            new { input = new { companyId = target.Id, shareCount = 10m } },
            token);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1_000_000m, (await after.BankAccounts.SingleAsync(a => a.Id == euros.Id)).Balance);
        if (holdsUsd)
        {
            var paid = bought.GetProperty("data").GetProperty("buyShares").GetProperty("totalValue").GetDecimal();
            Assert.True(paid > 0m);
            Assert.Equal(1_000_000m - paid, (await after.BankAccounts.SingleAsync(a => a.Id == dollars.Id)).Balance);
        }
        else
        {
            Assert.Equal("BANK_ACCOUNT_REQUIRED",
                bought.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task AnOrderRestingOnADeposit_IsCancelledAndItsCashGoesBack()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var listed = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Listed", TotalSharesIssued = 100m };
        var bidder = Guid.NewGuid();
        var deposit = Account(bidder, "USD", 500m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (Guid.NewGuid(), 1);
        var sellerAccount = Account(Guid.NewGuid(), "USD", 0m);
        LimitOrder Order(string side, BankAccount account, decimal reserved) => new()
        {
            Id = Guid.NewGuid(), CompanyId = listed.Id, StockSymbol = "LIS", Side = side, LimitPrice = 10m,
            Quantity = 5, OwnerCompanyId = account.CompanyId, SettlementBankAccountId = account.Id,
            ReservedCashRemaining = reserved,
        };
        var buy = Order(LimitOrderSide.Buy, deposit, 50m);
        var sell = Order(LimitOrderSide.Sell, sellerAccount, 0m);
        db.Companies.Add(listed);
        db.BankAccounts.AddRange(deposit, sellerAccount);
        db.LimitOrders.AddRange(buy, sell);
        await db.SaveChangesAsync();

        await StockLimitOrderMatchingService.MatchForCompanyAsync(db, listed.Id, 2);
        await db.SaveChangesAsync();

        Assert.Equal((LimitOrderStatus.Cancelled, 0m, 550m), (buy.Status, buy.ReservedCashRemaining, deposit.Balance));
        Assert.Equal((LimitOrderStatus.Open, 0m), (sell.Status, sellerAccount.Balance));
        Assert.Empty(db.LimitOrderExecutions);
    }
}
