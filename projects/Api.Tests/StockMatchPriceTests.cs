using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

/// <summary>A match trades at the limit of the order that was waiting (#772).</summary>
public sealed class StockMatchPriceTests
{
    private static BankAccount Account(decimal balance) => new()
    {
        Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), CurrencyCode = "USD", Balance = balance,
        AccountNumber = $"{Random.Shared.NextInt64(1_000_000_000_000_000L, 9_999_999_999_999_999L)}",
    };

    [Theory]
    [InlineData(1, 2, 12)] // the bid waits: a low incoming sell gets it
    [InlineData(2, 1, 8)] // the offer waits: a high incoming buy pays only that
    [InlineData(1, 1, 12)] // within one tick the earlier time counts
    public async Task TheWaitingOrderSetsThePrice(int buyTick, int sellTick, int price)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var listed = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Listed", TotalSharesIssued = 100m };
        var buyer = Account(0m);
        var seller = Account(0m);
        LimitOrder Order(string side, BankAccount account, decimal limit, long tick, decimal reserved) => new()
        {
            Id = Guid.NewGuid(), CompanyId = listed.Id, StockSymbol = "LIS", Side = side, LimitPrice = limit,
            Quantity = 5, OwnerCompanyId = account.CompanyId, SettlementBankAccountId = account.Id,
            ReservedCashRemaining = reserved, CreatedAtTick = tick,
            CreatedAtUtc = DateTime.UnixEpoch.AddSeconds(side == LimitOrderSide.Buy ? 1 : 2),
        };
        db.Companies.Add(listed);
        db.BankAccounts.AddRange(buyer, seller);
        db.Shareholdings.Add(new Shareholding
        {
            Id = Guid.NewGuid(), CompanyId = listed.Id, OwnerCompanyId = seller.CompanyId, ShareCount = 5m,
        });
        db.LimitOrders.AddRange(
            Order(LimitOrderSide.Buy, buyer, 12m, buyTick, 60m),
            Order(LimitOrderSide.Sell, seller, 8m, sellTick, 0m));
        await db.SaveChangesAsync();

        await StockLimitOrderMatchingService.MatchForCompanyAsync(db, listed.Id, 3);
        await db.SaveChangesAsync();

        // The buyer reserved 12 a share: what the price leaves over comes back.
        Assert.Equal((price, 60m - price * 5m, price * 5m),
            ((int)(await db.LimitOrderExecutions.SingleAsync()).Price, buyer.Balance, seller.Balance));
    }
}
