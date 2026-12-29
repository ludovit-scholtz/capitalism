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
