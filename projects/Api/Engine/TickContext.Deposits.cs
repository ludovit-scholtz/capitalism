using Api.Data.Entities;
using Api.Utilities;

namespace Api.Engine;

public sealed partial class TickContext
{
    /// <summary>
    /// Opens an ordinary account for money on its way to a company that has none, such as one with everything deposited.
    /// </summary>
    public async Task EnsureSpendableAccountAsync(Guid companyId, string? currencyCode = null)
    {
        var accounts = GetCompanyBankAccounts(companyId);
        var existing = currencyCode is null
            ? CompanyBankingService.FindAnyPreferredAccount(accounts)
            : CompanyBankingService.FindPreferredAccount(accounts, currencyCode);
        if (existing is not null)
            return;

        var opened = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(Db, companyId, currencyCode ?? "USD");
        BankAccountsById.TryAdd(opened.Id, opened);
    }

    /// <summary>
    /// Makes <paramref name="charge"/> payable from <paramref name="account"/>. Deposits are touched only when the company's
    /// everyday accounts together cannot cover it: money merely sitting in another account is for the player to move.
    /// </summary>
    public async Task CoverChargeAsync(Guid companyId, decimal charge, string currencyCode, BankAccount? account)
    {
        if (CompanyBankingService.GetOrdinaryBalance(GetCompanyBankAccounts(companyId), currencyCode) >= charge)
            return;

        await CoverFromDepositsAsync(companyId, charge - (account?.Balance ?? 0m), currencyCode, account);
    }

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
