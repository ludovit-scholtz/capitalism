using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>
    /// A personal deposit used to stand in for the wallet in its currency. Wallet lookups now skip deposits, so one opened
    /// without a wallet gets it here, along with the balance. Personal deposits earn nothing and are not counted in the
    /// bank's total deposits, so moving the money changes nothing for the bank. New deposits are opened with a wallet.
    /// </summary>
    internal static async Task EnsureWalletsForPersonalDepositsAsync(AppDbContext db)
    {
        var deposits = await db.BankAccounts
            .Where(deposit => deposit.PlayerId != null && deposit.CompanyId == null && deposit.BankBuildingId != null
                && deposit.ClosedAtUtc == null
                && !db.BankAccounts.Any(wallet => wallet.PlayerId == deposit.PlayerId && wallet.BankBuildingId == null
                    && wallet.CurrencyCode == deposit.CurrencyCode))
            .ToListAsync();

        foreach (var deposit in deposits)
        {
            var wallet = await PersonalBankAccountService.EnsureTrackedAccountAsync(db, deposit.PlayerId!.Value, deposit.CurrencyCode);
            wallet.Balance += deposit.Balance;
            deposit.Balance = 0m;
            // The alert follows the money: the emptied deposit cannot be refilled.
            wallet.AlertMinBalanceThreshold ??= deposit.AlertMinBalanceThreshold;
            deposit.AlertMinBalanceThreshold = null;
            deposit.ConcurrencyToken = Guid.NewGuid();
        }

        await db.SaveChangesAsync();
    }
}
