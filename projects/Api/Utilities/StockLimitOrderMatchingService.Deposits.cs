using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

public static partial class StockLimitOrderMatchingService
{
    /// <summary>
    /// Cancels an order and returns its reserve. A closed account can take nothing back, so the reserve then goes to the
    /// owner's open account of the same currency, where the statement row is filed too, and the owner is told.
    /// </summary>
    public static async Task CancelAndRefundAsync(
        AppDbContext db, LimitOrder order, BankAccount? account, long currentTick, CancellationToken ct = default)
    {
        // An order whose owner was deleted has nobody to return the reserve to.
        var ownerless = order.OwnerCompanyId is null && order.OwnerPlayerId is null;
        if (account is { ClosedAtUtc: null } || order.ReservedCashRemaining <= 0m || ownerless)
        {
            // Nothing is added to the account when there is no reserve, so which one it is does not matter.
            if (account is null or { ClosedAtUtc: not null })
            {
                CancelOrderWithoutRelease(order, currentTick);
            }
            else
            {
                CancelOrderAndRelease(db, order, account, currentTick);
            }

            return;
        }

        account ??= await db.BankAccounts.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == order.SettlementBankAccountId, ct);
        var currency = account?.CurrencyCode ?? PersonalBankAccountService.SettlementCurrencyCode;
        var into = order.OwnerCompanyId is Guid companyId
            ? await CompanyBankingService.EnsurePreferredAccountAsync(db, companyId, currency, ct)
            : await PersonalBankAccountService.EnsureTrackedAccountAsync(db, order.OwnerPlayerId!.Value, currency, ct);
        order.SettlementBankAccountId = into.Id;
        CancelOrderAndRelease(db, order, into, currentTick);
        await NotifyOwnerAsync(
            db, order,
            new NotificationText(
                "orderAccountClosed",
                "Stock order cancelled",
                $"The account of your {order.StockSymbol} order is closed. It was cancelled and its cash returned to account {into.AccountNumber}.",
                new { symbol = order.StockSymbol, account = into.AccountNumber }),
            currentTick, ct);
    }

    internal static async Task NotifyOwnerAsync(AppDbContext db, LimitOrder order, NotificationText text, long currentTick, CancellationToken ct)
    {
        var owner = order.OwnerPlayerId
            ?? await db.Companies.Where(company => company.Id == order.OwnerCompanyId)
                .Select(company => (Guid?)company.PlayerId)
                .FirstOrDefaultAsync(ct);
        if (owner is Guid playerId)
        {
            PlayerNotificationService.Add(
                db, playerId, PlayerNotificationType.Generic, text, currentTick,
                companyId: order.OwnerCompanyId);
        }
    }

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

            await NotifyOwnerAsync(
                db,
                order,
                new NotificationText(
                    returned.Length > 0 ? "orderOnDepositReturned" : "orderOnDeposit",
                    "Stock order cancelled",
                    $"Your {order.StockSymbol} order settled on a bank deposit, which cannot trade. It was cancelled{returned}.",
                    new { symbol = order.StockSymbol }),
                currentTick, ct);
        }
    }
}
