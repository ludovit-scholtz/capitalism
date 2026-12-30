using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using HotChocolate;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

public static partial class StockLimitOrderMatchingService
{
    private static readonly SemaphoreSlim OrderBookGate = new(1, 1);

    /// <summary>
    /// One change to the order book at a time in this process: placing, cancelling, matching and closing a settlement
    /// account each read the book and then write it. The tokens rotated here make a writer outside the gate that checks
    /// them fail instead of saving over these changes; it does not protect these paths from such a writer.
    /// </summary>
    public static async Task<IDisposable> LockOrderBookAsync(CancellationToken ct = default)
    {
        await OrderBookGate.WaitAsync(ct);
        return new OrderBookLock();
    }

    private sealed class OrderBookLock : IDisposable
    {
        public void Dispose() => OrderBookGate.Release();
    }

    public static async Task MatchForCompanyAsync(AppDbContext db, Guid companyId, long currentTick, CancellationToken ct = default)
    {
        var buyOrders = await db.LimitOrders
            .Where(order => order.CompanyId == companyId
                && order.Side == LimitOrderSide.Buy
                && (order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled))
            .OrderByDescending(order => order.LimitPrice)
            .ThenBy(order => order.CreatedAtTick)
            .ThenBy(order => order.CreatedAtUtc)
            .ToListAsync(ct);

        var sellOrders = await db.LimitOrders
            .Where(order => order.CompanyId == companyId
                && order.Side == LimitOrderSide.Sell
                && (order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled))
            .OrderBy(order => order.LimitPrice)
            .ThenBy(order => order.CreatedAtTick)
            .ThenBy(order => order.CreatedAtUtc)
            .ToListAsync(ct);

        // Nothing crosses unless the best bid reaches the best ask.
        if (buyOrders.Count == 0 || sellOrders.Count == 0 || buyOrders[0].LimitPrice < sellOrders[0].LimitPrice)
        {
            return;
        }

        var company = await db.Companies.FirstOrDefaultAsync(candidate => candidate.Id == companyId, ct);
        if (company is null)
        {
            return;
        }

        var shareholdings = await db.Shareholdings
            .Where(holding => holding.CompanyId == companyId)
            .ToListAsync(ct);
        var accountIds = buyOrders.Concat(sellOrders).Select(order => order.SettlementBankAccountId).Distinct().ToList();
        var bankAccounts = await db.BankAccounts
            .Where(account => accountIds.Contains(account.Id) && account.ClosedAtUtc == null)
            .ToDictionaryAsync(account => account.Id, ct);

        await CancelOrdersOnDepositsAsync(db, buyOrders, sellOrders, bankAccounts, currentTick, ct);

        var buyIndex = 0;
        var sellIndex = 0;
        while (buyIndex < buyOrders.Count && sellIndex < sellOrders.Count)
        {
            var buy = buyOrders[buyIndex];
            var sell = sellOrders[sellIndex];

            if (buy.LimitPrice < sell.LimitPrice)
            {
                break;
            }

            var buyRemaining = buy.Quantity - buy.FilledQuantity;
            var sellRemaining = sell.Quantity - sell.FilledQuantity;
            if (buyRemaining <= 0)
            {
                buyIndex++;
                continue;
            }

            if (sellRemaining <= 0)
            {
                sellIndex++;
                continue;
            }

            if (!bankAccounts.TryGetValue(buy.SettlementBankAccountId, out var buyerAccount))
            {
                await CancelAndRefundAsync(db, buy, null, currentTick, ct);
                buyIndex++;
                continue;
            }

            if (!bankAccounts.TryGetValue(sell.SettlementBankAccountId, out var sellerAccount))
            {
                CancelOrderWithoutRelease(sell, currentTick);
                sellIndex++;
                continue;
            }

            var tradeQuantity = Math.Min(buyRemaining, sellRemaining);
            var sellHolding = FindHolding(shareholdings, companyId, sell.OwnerPlayerId, sell.OwnerCompanyId);
            if (sellHolding is null || sellHolding.ShareCount <= 0m)
            {
                CancelOrderWithoutRelease(sell, currentTick);
                sellIndex++;
                continue;
            }

            var availableSellSharesDecimal = decimal.Truncate(sellHolding.ShareCount);
            var availableSellShares = availableSellSharesDecimal > int.MaxValue
                ? int.MaxValue
                : decimal.ToInt32(availableSellSharesDecimal);
            if (availableSellShares <= 0)
            {
                CancelOrderWithoutRelease(sell, currentTick);
                sellIndex++;
                continue;
            }

            if (tradeQuantity > availableSellShares)
            {
                tradeQuantity = availableSellShares;
            }

            if (tradeQuantity <= 0)
            {
                sellIndex++;
                continue;
            }

            // The order that was waiting sets the price, so the one arriving gets the better of the two limits.
            var buyWasWaiting = (buy.CreatedAtTick, buy.CreatedAtUtc).CompareTo((sell.CreatedAtTick, sell.CreatedAtUtc)) < 0;
            var tradePrice = buyWasWaiting ? buy.LimitPrice : sell.LimitPrice;
            var limitReservedForFill = decimal.Round(buy.LimitPrice * tradeQuantity, 4, MidpointRounding.AwayFromZero);
            var tradeCost = decimal.Round(tradePrice * tradeQuantity, 4, MidpointRounding.AwayFromZero);
            if (buy.ReservedCashRemaining < limitReservedForFill)
            {
                CancelBuyAndRelease(db, buy, buyerAccount, currentTick);
                buyIndex++;
                continue;
            }

            buy.ReservedCashRemaining -= limitReservedForFill;
            // The fill spends the reserve: it comes back on the statement, and the purchase row below takes the price.
            RecordReserve(db, buy, limitReservedForFill, currentTick, buyerAccount);
            var rebate = decimal.Round(limitReservedForFill - tradeCost, 4, MidpointRounding.AwayFromZero);
            if (rebate > 0m)
            {
                buyerAccount.Balance += rebate;
            }

            sellerAccount.Balance += tradeCost;
            db.NoteWalletMovement(buyerAccount, WalletMovement.SharePurchase($"{tradeQuantity} {buy.StockSymbol}"), -tradeCost);
            db.NoteWalletMovement(sellerAccount, WalletMovement.ShareSale($"{tradeQuantity} {sell.StockSymbol}"), tradeCost);
            // A transfer or trade that read either balance before this fill must not save over it.
            if (rebate > 0m)
            {
                buyerAccount.ConcurrencyToken = Guid.NewGuid();
            }

            sellerAccount.ConcurrencyToken = Guid.NewGuid();
            await ReservePersonalSaleTaxAsync(db, sell, tradeCost, ct);
            sellHolding.ShareCount = decimal.Round(sellHolding.ShareCount - tradeQuantity, 4, MidpointRounding.AwayFromZero);
            if (sellHolding.ShareCount <= 0m)
            {
                db.Shareholdings.Remove(sellHolding);
                shareholdings.Remove(sellHolding);
            }

            var buyHolding = FindHolding(shareholdings, companyId, buy.OwnerPlayerId, buy.OwnerCompanyId);
            if (buyHolding is null)
            {
                buyHolding = new Shareholding
                {
                    Id = Guid.NewGuid(),
                    CompanyId = companyId,
                    OwnerPlayerId = buy.OwnerPlayerId,
                    OwnerCompanyId = buy.OwnerCompanyId,
                    ShareCount = 0m,
                };
                db.Shareholdings.Add(buyHolding);
                shareholdings.Add(buyHolding);
            }

            buyHolding.ShareCount = decimal.Round(buyHolding.ShareCount + tradeQuantity, 4, MidpointRounding.AwayFromZero);
            buy.ConcurrencyToken = Guid.NewGuid();
            sell.ConcurrencyToken = Guid.NewGuid();
            buy.FilledQuantity += tradeQuantity;
            sell.FilledQuantity += tradeQuantity;
            buy.UpdatedAtTick = currentTick;
            buy.UpdatedAtUtc = DateTime.UtcNow;
            sell.UpdatedAtTick = currentTick;
            sell.UpdatedAtUtc = DateTime.UtcNow;
            buy.Status = buy.FilledQuantity >= buy.Quantity ? LimitOrderStatus.Filled : LimitOrderStatus.PartiallyFilled;
            sell.Status = sell.FilledQuantity >= sell.Quantity ? LimitOrderStatus.Filled : LimitOrderStatus.PartiallyFilled;

            if (buy.Status == LimitOrderStatus.Filled && buy.ReservedCashRemaining > 0m)
            {
                buyerAccount.Balance += buy.ReservedCashRemaining;
                buyerAccount.ConcurrencyToken = Guid.NewGuid();
                RecordReserve(db, buy, buy.ReservedCashRemaining, currentTick, buyerAccount);
                buy.ReservedCashRemaining = 0m;
            }

            db.LimitOrderExecutions.Add(new LimitOrderExecution
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                StockSymbol = buy.StockSymbol,
                BuyOrderId = buy.Id,
                SellOrderId = sell.Id,
                Price = tradePrice,
                Quantity = tradeQuantity,
                ExecutedAtTick = currentTick,
                ExecutedAtUtc = DateTime.UtcNow,
            });

            await RecordSharePriceHistoryAsync(db, companyId, tradePrice, currentTick, ct);
            RecordPersonalTradeIfNeeded(db, buy, company, tradeQuantity, tradePrice, currentTick, TradeDirection.Buy);
            RecordPersonalTradeIfNeeded(db, sell, company, tradeQuantity, tradePrice, currentTick, TradeDirection.Sell);
            RecordCompanyLedgerIfNeeded(db, buy, company, tradeQuantity, tradePrice, currentTick, isBuy: true);
            RecordCompanyLedgerIfNeeded(db, sell, company, tradeQuantity, tradePrice, currentTick, isBuy: false);

            if (buy.Status == LimitOrderStatus.Filled)
            {
                buyIndex++;
            }

            if (sell.Status == LimitOrderStatus.Filled)
            {
                sellIndex++;
            }
        }
    }

    /// <summary>A person's sale holds back the same share for the year-end tax as a direct share sale does.</summary>
    private static async Task ReservePersonalSaleTaxAsync(AppDbContext db, LimitOrder sell, decimal proceeds, CancellationToken ct)
    {
        if (sell.OwnerPlayerId is not Guid playerId)
        {
            return;
        }

        var seller = await db.Players.FindAsync([playerId], ct);
        if (seller is not null)
        {
            seller.ConcurrencyToken = Guid.NewGuid();
            seller.PersonalTaxReserve += decimal.Round(proceeds * GameConstants.PersonalStockSaleTaxRate, 4, MidpointRounding.AwayFromZero);
        }
    }

    /// <summary>Whether a resting order still settles on the account, so closing it would strand the order's money.</summary>
    public static Task<bool> HasOpenOrdersAsync(AppDbContext db, Guid bankAccountId, CancellationToken ct = default)
        => db.LimitOrders.AsNoTracking().AnyAsync(
            order => order.SettlementBankAccountId == bankAccountId
                && (order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled),
            ct);

    /// <summary>
    /// Cancels and refunds every open order placed by a company or for its shares, before the company is removed. Without
    /// this its own orders lose their owner and can never be cancelled, and orders for its shares are deleted with their cash.
    /// The trade records of its shares go too: the database will not delete an order that one of them still points at.
    /// </summary>
    public static async Task CancelOrdersInvolvingAsync(AppDbContext db, Guid companyId, long currentTick, CancellationToken ct = default)
    {
        var orders = await db.LimitOrders
            .Where(order => (order.CompanyId == companyId || order.OwnerCompanyId == companyId)
                && (order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled))
            .ToListAsync(ct);
        db.LimitOrderExecutions.RemoveRange(await db.LimitOrderExecutions.Where(e => e.CompanyId == companyId).ToListAsync(ct));
        var accountIds = orders.Select(order => order.SettlementBankAccountId).Distinct().ToList();
        var accounts = await db.BankAccounts.Where(account => accountIds.Contains(account.Id)).ToDictionaryAsync(account => account.Id, ct);
        foreach (var order in orders)
        {
            await CancelAndRefundAsync(db, order, accounts[order.SettlementBankAccountId], currentTick, ct);
        }
    }

    public static IError OpenOrdersError()
        => ErrorBuilder.New()
            .SetMessage("This account still has open stock orders. Cancel them before closing the account.")
            .SetCode("ACCOUNT_HAS_OPEN_ORDERS")
            .Build();

    public static decimal ComputeReservedBuyCash(decimal limitPrice, int quantity)
        => decimal.Round(limitPrice * quantity, 4, MidpointRounding.AwayFromZero);

    public static async Task<decimal> GetReservedBuyCashAsync(
        AppDbContext db,
        Guid? ownerPlayerId,
        Guid? ownerCompanyId,
        Guid settlementBankAccountId,
        CancellationToken ct = default)
    {
        return await db.LimitOrders
            .Where(order =>
                order.Side == LimitOrderSide.Buy
                && (order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled)
                && order.SettlementBankAccountId == settlementBankAccountId
                && order.OwnerPlayerId == ownerPlayerId
                && order.OwnerCompanyId == ownerCompanyId)
            .SumAsync(order => order.ReservedCashRemaining, ct);
    }

    public static async Task<int> GetReservedSellSharesAsync(
        AppDbContext db,
        Guid companyId,
        Guid? ownerPlayerId,
        Guid? ownerCompanyId,
        CancellationToken ct = default)
    {
        return await db.LimitOrders
            .Where(order =>
                order.CompanyId == companyId
                && order.Side == LimitOrderSide.Sell
                && (order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled)
                && order.OwnerPlayerId == ownerPlayerId
                && order.OwnerCompanyId == ownerCompanyId)
            .SumAsync(order => order.Quantity - order.FilledQuantity, ct);
    }

    /// <summary>
    /// The statement row for cash a company's buy order sets aside (negative) or gets back (positive), so the account's
    /// rows add up to its balance while the order rests. A person's row is noted on the wallet given as <paramref name="account"/>.
    /// </summary>
    public static void RecordReserve(AppDbContext db, LimitOrder order, decimal amount, long tick, BankAccount? account = null)
    {
        if (!order.OwnerCompanyId.HasValue || amount == 0m)
        {
            if (account is not null)
            {
                db.NoteWalletMovement(account, WalletMovement.OrderReserve(order.StockSymbol, amount), amount);
            }

            return;
        }

        db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            CompanyId = order.OwnerCompanyId.Value,
            BankAccountId = order.SettlementBankAccountId,
            Category = LedgerCategory.StockOrderReserve,
            Description = amount < 0m
                ? $"Cash set aside for a {order.StockSymbol} buy order"
                : $"Cash released from a {order.StockSymbol} buy order",
            Amount = amount,
            RecordedAtTick = tick,
            RecordedAtUtc = DateTime.UtcNow,
        });
    }

    public static void CancelOrderAndRelease(AppDbContext db, LimitOrder order, BankAccount settlementAccount, long currentTick)
    {
        if (order.ReservedCashRemaining > 0m)
        {
            RecordReserve(db, order, order.ReservedCashRemaining, currentTick, settlementAccount);
            settlementAccount.Balance += order.ReservedCashRemaining;
            settlementAccount.ConcurrencyToken = Guid.NewGuid();
            order.ReservedCashRemaining = 0m;
        }

        order.Status = LimitOrderStatus.Cancelled;
        order.ConcurrencyToken = Guid.NewGuid();
        order.UpdatedAtTick = currentTick;
        order.UpdatedAtUtc = DateTime.UtcNow;
    }

    private static void CancelOrderWithoutRelease(LimitOrder order, long currentTick)
    {
        order.Status = LimitOrderStatus.Cancelled;
        order.ConcurrencyToken = Guid.NewGuid();
        order.UpdatedAtTick = currentTick;
        order.UpdatedAtUtc = DateTime.UtcNow;
        order.ReservedCashRemaining = 0m;
    }

    private static void CancelBuyAndRelease(AppDbContext db, LimitOrder order, BankAccount settlementAccount, long currentTick)
    {
        if (order.ReservedCashRemaining > 0m)
        {
            RecordReserve(db, order, order.ReservedCashRemaining, currentTick, settlementAccount);
            settlementAccount.Balance += order.ReservedCashRemaining;
            settlementAccount.ConcurrencyToken = Guid.NewGuid();
        }

        CancelOrderWithoutRelease(order, currentTick);
    }

    private static Shareholding? FindHolding(
        IReadOnlyCollection<Shareholding> shareholdings,
        Guid companyId,
        Guid? ownerPlayerId,
        Guid? ownerCompanyId)
    {
        return shareholdings.FirstOrDefault(holding =>
            holding.CompanyId == companyId
            && holding.OwnerPlayerId == ownerPlayerId
            && holding.OwnerCompanyId == ownerCompanyId);
    }

    private static async Task RecordSharePriceHistoryAsync(
        AppDbContext db,
        Guid companyId,
        decimal sharePrice,
        long currentTick,
        CancellationToken ct)
    {
        var latest = await db.SharePriceHistoryEntries
            .Where(entry => entry.CompanyId == companyId && entry.RecordedAtTick == currentTick)
            .OrderByDescending(entry => entry.RecordedAtUtc)
            .FirstOrDefaultAsync(ct);
        if (latest is null)
        {
            db.SharePriceHistoryEntries.Add(new SharePriceHistoryEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                SharePrice = sharePrice,
                RecordedAtTick = currentTick,
                RecordedAtUtc = DateTime.UtcNow,
            });
            return;
        }

        latest.SharePrice = sharePrice;
        latest.RecordedAtUtc = DateTime.UtcNow;
    }

    private static void RecordPersonalTradeIfNeeded(
        AppDbContext db,
        LimitOrder order,
        Company company,
        int shareCount,
        decimal tradePrice,
        long currentTick,
        string direction)
    {
        if (!order.OwnerPlayerId.HasValue)
        {
            return;
        }

        var totalValue = decimal.Round(tradePrice * shareCount, 4, MidpointRounding.AwayFromZero);
        db.PersonTradeRecords.Add(new PersonTradeRecord
        {
            Id = Guid.NewGuid(),
            PlayerId = order.OwnerPlayerId.Value,
            CompanyId = company.Id,
            Direction = direction,
            ShareCount = shareCount,
            PricePerShare = tradePrice,
            TotalValue = totalValue,
            RecordedAtTick = currentTick,
            RecordedAtUtc = DateTime.UtcNow,
        });
    }

    private static void RecordCompanyLedgerIfNeeded(
        AppDbContext db,
        LimitOrder order,
        Company company,
        int shareCount,
        decimal tradePrice,
        long currentTick,
        bool isBuy)
    {
        if (!order.OwnerCompanyId.HasValue)
        {
            return;
        }

        var totalValue = decimal.Round(tradePrice * shareCount, 4, MidpointRounding.AwayFromZero);
        db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            CompanyId = order.OwnerCompanyId.Value,
            BankAccountId = order.SettlementBankAccountId,
            Category = isBuy ? LedgerCategory.StockPurchase : LedgerCategory.StockSale,
            Description = isBuy
                ? $"Limit-order buy {shareCount} shares in {company.Name} @ {tradePrice:0.0000}"
                : $"Limit-order sell {shareCount} shares in {company.Name} @ {tradePrice:0.0000}",
            Amount = isBuy ? -totalValue : totalValue,
            RecordedAtTick = currentTick,
            RecordedAtUtc = DateTime.UtcNow,
        });
    }
}
