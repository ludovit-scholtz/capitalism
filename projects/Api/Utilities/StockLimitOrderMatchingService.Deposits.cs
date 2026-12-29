using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

public static partial class StockLimitOrderMatchingService
{
    /// <summary>
    /// An order placed on a bank deposit before that was refused must not trade from it: it is cancelled, its cash goes
    /// back to the deposit and its owner is told.
    /// </summary>
    /// <summary>A closed account can take nothing back, so the reserve goes to the owner's open account of its currency.</summary>
    private static async Task CancelBuyOfClosedAccountAsync(AppDbContext db, LimitOrder order, long currentTick, CancellationToken ct)
    {
        var closed = await db.BankAccounts.AsNoTracking()
            .FirstOrDefaultAsync(account => account.Id == order.SettlementBankAccountId, ct);
        var currency = closed?.CurrencyCode ?? PersonalBankAccountService.SettlementCurrencyCode;
        var into = order.OwnerCompanyId is Guid companyId
            ? await CompanyBankingService.EnsurePreferredAccountAsync(db, companyId, currency, ct)
            : order.OwnerPlayerId is Guid playerId
                ? await PersonalBankAccountService.EnsureTrackedAccountAsync(db, playerId, currency, ct)
                : null;
        if (into is null)
        {
            CancelOrderWithoutRelease(order, currentTick);
            return;
        }

        CancelOrderAndRelease(db, order, into, currentTick);
    }

    private static async Task CancelOrdersOnDepositsAsync(
        AppDbContext db,
        List<LimitOrder> buyOrders,
        List<LimitOrder> sellOrders,
        Dictionary<Guid, BankAccount> bankAccounts,
        long currentTick,
        CancellationToken ct)
    {
        foreach (var order in buyOrders.Concat(sellOrders).ToList())
        {
            if (!bankAccounts.TryGetValue(order.SettlementBankAccountId, out var held) || !held.IsBankDeposit)
            {
                continue;
            }

            var returned = order.ReservedCashRemaining > 0m ? " and its cash returned" : string.Empty;
            CancelOrderAndRelease(db, order, held, currentTick);
            _ = order.Side == LimitOrderSide.Buy ? buyOrders.Remove(order) : sellOrders.Remove(order);

            var owner = order.OwnerPlayerId
                ?? await db.Companies.Where(company => company.Id == order.OwnerCompanyId)
                    .Select(company => (Guid?)company.PlayerId)
                    .FirstOrDefaultAsync(ct);
            if (owner is Guid playerId)
            {
                PlayerNotificationService.Add(
                    db,
                    playerId,
                    PlayerNotificationType.Generic,
                    "Stock order cancelled",
                    $"Your {order.StockSymbol} order settled on a bank deposit, which cannot trade. It was cancelled{returned}.",
                    currentTick,
                    companyId: order.OwnerCompanyId);
            }
        }
    }
}
