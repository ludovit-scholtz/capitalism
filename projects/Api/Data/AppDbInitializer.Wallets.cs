using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>
    /// Personal deposits earned nothing, could not be paid into and were not counted by their bank, so they are retired:
    /// what one holds moves to the player's wallet, orders settling on it move with it, and it is closed. The bank paid
    /// in none of that money, so nothing changes for it. Runs on every start and finds nothing the second time.
    /// </summary>
    internal static async Task RetirePersonalDepositsAsync(AppDbContext db)
    {
        var deposits = await db.BankAccounts
            .Where(deposit => deposit.PlayerId != null && deposit.CompanyId == null && deposit.BankBuildingId != null
                && deposit.ClosedAtUtc == null)
            .ToListAsync();
        if (deposits.Count == 0)
        {
            return;
        }

        var tick = await db.GameStates.AsNoTracking().Select(state => state.CurrentTick).FirstOrDefaultAsync();
        foreach (var deposit in deposits)
        {
            var wallet = await PersonalBankAccountService.EnsureTrackedAccountAsync(db, deposit.PlayerId!.Value, deposit.CurrencyCode);
            wallet.Balance += deposit.Balance;
            wallet.AlertMinBalanceThreshold ??= deposit.AlertMinBalanceThreshold;
            wallet.ConcurrencyToken = Guid.NewGuid();

            var orders = await db.LimitOrders.Where(order => order.SettlementBankAccountId == deposit.Id).ToListAsync();
            orders.ForEach(order => order.SettlementBankAccountId = wallet.Id);

            deposit.Balance = 0m;
            deposit.AlertMinBalanceThreshold = null;
            deposit.ClosedAtTick = tick;
            deposit.ClosedAtUtc = DateTime.UtcNow;
            deposit.ConcurrencyToken = Guid.NewGuid();
            // One at a time, so a second deposit of the same currency finds the wallet just created.
            await db.SaveChangesAsync();
        }
    }
}
