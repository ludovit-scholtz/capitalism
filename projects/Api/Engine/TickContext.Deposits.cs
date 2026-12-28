using Api.Data.Entities;
using Api.Utilities;

namespace Api.Engine;

public sealed partial class TickContext
{
    private HashSet<Guid>? _depositors;

    /// <summary>Most companies have no deposit, and a tick asks about every charge.</summary>
    private bool HasDeposits(Guid companyId)
        => (_depositors ??= BankAccountsById.Values
                .Where(account => account.IsCustomerDeposit && account.CompanyId.HasValue)
                .Select(account => account.CompanyId!.Value)
                .ToHashSet())
            .Contains(companyId);

    /// <summary>
    /// Makes an all-or-nothing <paramref name="charge"/> payable from <paramref name="account"/>. Deposits are touched only
    /// when the company's everyday accounts together cannot cover it (money merely sitting in another account is for the
    /// player to move), and only when they can actually make it payable.
    /// </summary>
    public async Task CoverChargeAsync(Guid companyId, decimal charge, string currencyCode, BankAccount? account)
    {
        if (charge <= 0m || !HasDeposits(companyId))
            return;

        // A bank's capital is the last resort, so it does not count as money to pay with here.
        if (account is { IsBaseCapitalDeposit: true })
            account = null;

        currencyCode = account?.CurrencyCode ?? currencyCode;
        var accounts = GetCompanyBankAccounts(companyId).ToList();
        if (CompanyBankingService.GetOrdinaryBalance(accounts, currencyCode) >= charge)
            return;

        var shortfall = charge - Math.Max(0m, account?.Balance ?? 0m);
        if (accounts.Where(a => a.IsCustomerDeposit && a.CurrencyCode == currencyCode).Sum(a => a.Balance) < shortfall)
            return;

        await CoverFromDepositsAsync(companyId, shortfall, currencyCode, account);
    }

    /// <summary>
    /// Withdraws from the company's deposits what a charge that may be paid in part is short of; see
    /// <see cref="CustomerDeposits"/>.
    /// </summary>
    public async Task CoverFromDepositsAsync(Guid companyId, decimal shortfall, string? currencyCode = null, BankAccount? into = null)
    {
        if (shortfall <= 0m || !HasDeposits(companyId))
            return;

        foreach (var account in await CustomerDeposits.CoverShortfallAsync(Db, companyId, shortfall, CurrentTick, currencyCode, into))
            BankAccountsById.TryAdd(account.Id, account);
    }
}
