using Api.Data.Entities;
using Api.Utilities;

namespace Api.Engine;

public sealed partial class TickContext
{
    private HashSet<Guid>? _depositors;

    /// <summary>Most companies have no deposit, and a tick asks about every charge.</summary>
    private bool HasDeposits(Guid companyId)
        => (_depositors ??= BankAccountsById.Values
                .Where(account => account.IsCustomerDeposit && account.Balance > 0m && account.ClosedAtUtc is null && account.CompanyId.HasValue)
                .Select(account => account.CompanyId!.Value)
                .ToHashSet())
            .Contains(companyId);

    /// <summary>
    /// Makes <paramref name="charge"/> payable from <paramref name="account"/>. Deposits are touched only when the company's
    /// everyday accounts together cannot cover it (money merely sitting in another account is for the player to move). A
    /// charge that is refused when it cannot be paid in full takes nothing unless the deposits can make it payable; one
    /// that is <paramref name="debitedRegardless"/> takes what they hold.
    /// </summary>
    public async Task CoverChargeAsync(
        Guid companyId, decimal charge, string currencyCode, BankAccount? account, bool debitedRegardless = false)
    {
        // A building assigned to its bank's own capital is paid from that capital.
        if (charge <= 0m || !HasDeposits(companyId) || account is { IsBaseCapitalDeposit: true })
            return;

        currencyCode = account?.CurrencyCode ?? currencyCode;
        var accounts = GetCompanyBankAccounts(companyId).ToList();
        if (CompanyBankingService.GetOrdinaryBalance(accounts, currencyCode) >= charge)
            return;

        // A charge refused unless paid in full needs the overdraft made good too.
        var balance = account?.Balance ?? 0m;
        var shortfall = charge - (debitedRegardless ? Math.Max(0m, balance) : balance);
        if (!debitedRegardless
            && accounts.Where(a => a.IsCustomerDeposit && a.CurrencyCode == currencyCode).Sum(a => a.Balance) < shortfall)
            return;

        await CoverFromDepositsAsync(companyId, shortfall, currencyCode, account, convertOwnCurrencies: true);
    }

    /// <summary>
    /// Withdraws from the company's deposits what a charge that may be paid in part is short of; see
    /// <see cref="CustomerDeposits"/>. Set <paramref name="convertOwnCurrencies"/> only for a charge paid from accounts
    /// of one currency.
    /// </summary>
    public async Task CoverFromDepositsAsync(
        Guid companyId, decimal shortfall, string? currencyCode = null, BankAccount? into = null, bool convertOwnCurrencies = false)
    {
        if (shortfall <= 0m || !HasDeposits(companyId))
            return;

        foreach (var account in await CustomerDeposits.CoverShortfallAsync(
                     Db, companyId, shortfall, CurrentTick, currencyCode, into, convertOwnCurrencies))
            BankAccountsById.TryAdd(account.Id, account);
    }
}
