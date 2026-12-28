using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine;

public sealed partial class TickContext : IDisposable
{
    private HashSet<Guid>? _depositors;
    private IDisposable? _depositLock;

    public void Dispose() => ReleaseDepositLock();

    /// <summary>Lets players move deposit money again, once the tick's withdrawals are saved.</summary>
    public void ReleaseDepositLock()
    {
        _depositLock?.Dispose();
        _depositLock = null;
    }

    /// <summary>Most companies have no deposit, and a tick asks about every charge.</summary>
    private bool HasDeposits(Guid companyId)
        => (_depositors ??= BankAccountsById.Values
                .Where(account => account.IsCustomerDeposit && account.CompanyId.HasValue)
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

        var shortfall = charge - Math.Max(0m, account?.Balance ?? 0m);
        if (!debitedRegardless
            && accounts.Where(a => a.IsCustomerDeposit && a.CurrencyCode == currencyCode).Sum(a => a.Balance) < shortfall)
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

        // Kept until the tick is saved, so that a withdrawal by the player cannot pay the same money out twice.
        if (_depositLock is null)
        {
            _depositLock = await CustomerDeposits.TryLockAsync();
            foreach (var deposit in BankAccountsById.Values.Where(a => a.IsCustomerDeposit).ToList())
            {
                if (Db.Entry(deposit).State == EntityState.Unchanged)
                    await Db.Entry(deposit).ReloadAsync();
            }
        }

        foreach (var account in await CustomerDeposits.CoverShortfallAsync(Db, companyId, shortfall, CurrentTick, currencyCode, into))
            BankAccountsById.TryAdd(account.Id, account);
    }
}
