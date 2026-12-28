using Api.Data.Entities;
using Api.Utilities;

namespace Api.Engine;

public sealed partial class TickContext
{
    /// <summary>
    /// Withdraws from the company's deposits what an unavoidable charge is short of; see <see cref="CustomerDeposits"/>.
    /// </summary>
    public async Task CoverFromDepositsAsync(Guid companyId, decimal shortfall, string? currencyCode = null, BankAccount? into = null)
    {
        // Most companies have no deposit, and a tick asks often.
        if (shortfall <= 0m || !GetCompanyBankAccounts(companyId).Any(account => account.IsCustomerDeposit && account.Balance > 0m))
            return;

        foreach (var account in await CustomerDeposits.CoverShortfallAsync(Db, companyId, shortfall, CurrentTick, currencyCode, into))
            BankAccountsById.TryAdd(account.Id, account);
    }
}
