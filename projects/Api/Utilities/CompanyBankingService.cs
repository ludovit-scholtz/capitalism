using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

public static class CompanyBankingService
{
    public static decimal GetTotalBalance(IEnumerable<BankAccount> accounts)
        => GetActiveAccounts(accounts).Sum(account => account.Balance);

    public static decimal GetAvailableBalance(
        IEnumerable<BankAccount> accounts,
        string? currencyCode = null,
        Guid? excludeAccountId = null)
        => GetCandidateAccounts(accounts, currencyCode, excludeAccountId).Sum(account => account.Balance);

    public static decimal GetCurrencyBalance(IEnumerable<BankAccount> accounts, string currencyCode)
        => GetActiveAccounts(accounts)
            .Where(account => string.Equals(account.CurrencyCode, currencyCode, StringComparison.OrdinalIgnoreCase))
            .Sum(account => account.Balance);

    public static decimal GetTotalBalance(Company company)
        => GetTotalBalance(company.BankAccounts);

    public static BankAccount? FindPreferredAccount(
        IEnumerable<BankAccount> accounts,
        string currencyCode,
        Guid? excludeAccountId = null)
    {
        return GetCandidateAccounts(accounts, currencyCode, excludeAccountId).FirstOrDefault();
    }

    public static BankAccount? FindAnyPreferredAccount(
        IEnumerable<BankAccount> accounts,
        Guid? excludeAccountId = null)
    {
        return GetCandidateAccounts(accounts, null, excludeAccountId).FirstOrDefault();
    }

    /// <summary>
    /// What the company's everyday accounts hold: without customer deposits, and without the capital a bank of its own
    /// rests on, which is the last resort.
    /// </summary>
    public static decimal GetOrdinaryBalance(IEnumerable<BankAccount> accounts, string? currencyCode = null)
        => GetCandidateAccounts(accounts, currencyCode, null)
            .Where(account => !account.IsBaseCapitalDeposit)
            .Sum(account => account.Balance);

    /// <summary>Accounts that can pay in the given currency, in the order <see cref="TryDebit"/> drains them.</summary>
    public static IReadOnlyList<BankAccount> GetCandidateAccountsForPayment(
        IEnumerable<BankAccount> accounts,
        string currencyCode)
        => GetCandidateAccounts(accounts, currencyCode, null).ToList();

    /// <summary>
    /// Debits <paramref name="paid"/> and returns how to file <paramref name="total"/> on bank statements: one share per
    /// account money was taken from. Whatever the accounts did not pay (central bank funding) goes on the first share,
    /// or on <paramref name="fallbackAccountId"/> when nothing was taken.
    /// </summary>
    public static IReadOnlyList<(Guid? AccountId, decimal Amount)> DebitByAccount(
        IEnumerable<BankAccount> accounts,
        decimal paid,
        decimal total,
        string? currencyCode,
        Guid? fallbackAccountId,
        Guid? excludeAccountId = null)
    {
        var before = GetCandidateAccounts(accounts, currencyCode, excludeAccountId)
            .Select(account => (Account: account, account.Balance))
            .ToList();
        var debited = TryDebit(accounts, paid, currencyCode, excludeAccountId) ? paid : 0m;
        var shares = before
            .Where(item => item.Balance > item.Account.Balance)
            .Select(item => ((Guid?)item.Account.Id, Amount: item.Balance - item.Account.Balance))
            .ToList();
        if (shares.Count == 0)
        {
            return [(fallbackAccountId, total)];
        }

        shares[0] = (shares[0].Item1, shares[0].Amount + total - debited);
        return shares;
    }

    public static bool TryDebit(
        IEnumerable<BankAccount> accounts,
        decimal amount,
        string? currencyCode = null,
        Guid? excludeAccountId = null)
    {
        if (amount <= 0m)
        {
            return true;
        }

        if (GetAvailableBalance(accounts, currencyCode, excludeAccountId) < amount)
        {
            return false;
        }

        var remaining = amount;
        foreach (var account in GetCandidateAccounts(accounts, currencyCode, excludeAccountId))
        {
            if (remaining <= 0m)
            {
                break;
            }

            var debit = Math.Min(account.Balance, remaining);
            if (debit <= 0m)
            {
                continue;
            }

            account.Balance -= debit;
            account.ConcurrencyToken = Guid.NewGuid();
            remaining -= debit;
        }

        return remaining <= 0m;
    }

    public static bool TryCredit(
        IEnumerable<BankAccount> accounts,
        decimal amount,
        string? currencyCode,
        out BankAccount? creditedAccount,
        Guid? excludeAccountId = null)
    {
        if (amount <= 0m)
        {
            creditedAccount = null;
            return true;
        }

        creditedAccount = currencyCode is not null
            ? FindPreferredAccount(accounts, currencyCode, excludeAccountId)
            : FindAnyPreferredAccount(accounts, excludeAccountId);

        if (creditedAccount is null)
        {
            return false;
        }

        creditedAccount.Balance += amount;
        creditedAccount.ConcurrencyToken = Guid.NewGuid();
        return true;
    }

    /// <summary>What the company holds in its own currency; other currencies are converted before they are added.</summary>
    public static async Task<decimal> GetTotalBalanceAsync(
        AppDbContext db,
        Guid companyId,
        CancellationToken cancellationToken = default)
    {
        var balances = await db.BankAccounts
            .Where(account => account.CompanyId == companyId && account.ClosedAtUtc == null)
            .Select(account => new { account.Balance, account.CurrencyCode })
            .ToListAsync(cancellationToken);
        var currency = CompanyMoney.CompanyCurrency(await db.Buildings
            .Where(building => building.CompanyId == companyId)
            .Select(building => building.City.CurrencyCode)
            .ToListAsync(cancellationToken));
        if (balances.All(account => account.CurrencyCode == currency))
        {
            return balances.Sum(account => account.Balance);
        }

        var rates = await CompanyMoney.LoadRatesAsync(db);
        return balances.Sum(account => CompanyMoney.Convert(account.Balance, account.CurrencyCode, currency, rates));
    }

    public static async Task<decimal> GetCurrencyBalanceAsync(
        AppDbContext db,
        Guid companyId,
        string currencyCode,
        CancellationToken cancellationToken = default)
    {
        return await db.BankAccounts
            .Where(account => account.CompanyId == companyId
                && account.ClosedAtUtc == null
                && account.CurrencyCode == currencyCode)
            .SumAsync(account => account.Balance, cancellationToken);
    }

    /// <summary>
    /// The balance of the account a building without an assigned one pays from, as the tick picks it: the company's
    /// preferred account in the city's currency, else its preferred account of any.
    /// </summary>
    public static async Task<decimal> GetFundingBalanceAsync(AppDbContext db, Guid companyId, string? currencyCode)
    {
        var accounts = await db.BankAccounts.AsNoTracking().Where(account => account.CompanyId == companyId).ToListAsync();
        var funding = (string.IsNullOrWhiteSpace(currencyCode) ? null : FindPreferredAccount(accounts, currencyCode))
            ?? FindAnyPreferredAccount(accounts);
        return funding?.Balance ?? 0m;
    }

    public static async Task<BankAccount?> FindPreferredAccountAsync(
        AppDbContext db,
        Guid companyId,
        string currencyCode,
        Guid? excludeAccountId = null,
        CancellationToken cancellationToken = default)
    {
        var candidates = await db.BankAccounts
            .Where(account => account.CompanyId == companyId
                && account.ClosedAtUtc == null
                && account.CurrencyCode == currencyCode
                // Never a bank deposit: what comes back is charged for purchases and paid into.
                && (account.BankBuildingId == null || (account.DepositedAtTick == null && !account.IsBaseCapitalDeposit))
                && (!excludeAccountId.HasValue || account.Id != excludeAccountId.Value))
            .ToListAsync(cancellationToken);

        return candidates
            .OrderByDescending(account => account.Balance)
            .ThenBy(account => account.CreatedAtUtc)
            .ThenBy(account => account.Id)
            .FirstOrDefault();
    }

    public static async Task<BankAccount> EnsurePreferredAccountAsync(
        AppDbContext db,
        Guid companyId,
        string currencyCode,
        CancellationToken cancellationToken = default)
    {
        var account = await FindPreferredAccountAsync(db, companyId, currencyCode, cancellationToken: cancellationToken);
        if (account is not null)
        {
            return account;
        }

        return await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(
            db,
            companyId,
            currencyCode,
            cancellationToken);
    }

    private static IEnumerable<BankAccount> GetActiveAccounts(IEnumerable<BankAccount> accounts)
        => accounts.Where(account => account.ClosedAtUtc == null);

    private static IEnumerable<BankAccount> GetCandidateAccounts(
        IEnumerable<BankAccount> accounts,
        string? currencyCode,
        Guid? excludeAccountId)
    {
        // Customer deposits are never spent or paid into: see CustomerDeposits.
        var activeAccounts = GetActiveAccounts(accounts)
            .Where(account => !account.IsCustomerDeposit)
            .Where(account => !excludeAccountId.HasValue || account.Id != excludeAccountId.Value);

        if (!string.IsNullOrWhiteSpace(currencyCode))
        {
            activeAccounts = activeAccounts.Where(account => string.Equals(account.CurrencyCode, currencyCode, StringComparison.OrdinalIgnoreCase));
        }

        return activeAccounts
            .OrderBy(account => account.IsBaseCapitalDeposit)
            .ThenBy(account => account.IsBankDeposit)
            .ThenByDescending(account => account.Balance);
    }
}