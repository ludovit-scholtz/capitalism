using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// A company may hold money in several currencies, which are never added up one to one. Income, taxes and dividends are
/// totalled in USD and each account pays or receives in its own currency.
/// </summary>
public static class CompanyMoney
{
    public const string Usd = "USD";

    private const int Decimals = 2; // what an account balance keeps

    public static Task<Dictionary<string, decimal>> LoadRatesAsync(AppDbContext db)
        => FxRateHelper.BuildEurRatesLookupAsync(db, ["EUR", "CZK", "PLN", "USD", "GBP", "CNY", "INR"]);

    public static decimal ToUsd(decimal amount, string currencyCode, IReadOnlyDictionary<string, decimal> rates)
        => FxRateHelper.ConvertAmount(amount, currencyCode, Usd, rates);

    public static decimal FromUsd(decimal amount, string currencyCode, IReadOnlyDictionary<string, decimal> rates)
        => decimal.Round(FxRateHelper.ConvertAmount(amount, Usd, currencyCode, rates), Decimals, MidpointRounding.AwayFromZero);

    /// <summary>The currency of a company as a whole: that of its buildings' city, EUR when they differ.</summary>
    public static string CompanyCurrency(IEnumerable<string> buildingCurrencies)
    {
        var distinct = buildingCurrencies.Distinct().Take(2).ToList();
        return distinct.Count == 1 ? distinct[0] : "EUR";
    }

    /// <summary>
    /// The currency of each ledger row, by row id: that of its account, or of its building's city when it names no account,
    /// or else of the company.
    /// </summary>
    public static async Task<Dictionary<Guid, string>> RowCurrenciesAsync(
        AppDbContext db,
        IReadOnlyCollection<LedgerEntry> entries)
    {
        var accountIds = entries.Where(e => e.BankAccountId.HasValue).Select(e => e.BankAccountId!.Value).Distinct().ToList();
        var accountCurrencies = await db.BankAccounts.AsNoTracking()
            .Where(account => accountIds.Contains(account.Id))
            .ToDictionaryAsync(account => account.Id, account => account.CurrencyCode);
        var companyIds = entries.Select(e => e.CompanyId).Distinct().ToList();
        // Also buildings a row names that have since been sold.
        var namedBuildingIds = entries.Where(e => e.BankAccountId is null && e.BuildingId.HasValue)
            .Select(e => e.BuildingId!.Value).Distinct().ToList();
        var buildings = await db.Buildings.AsNoTracking()
            .Where(building => companyIds.Contains(building.CompanyId) || namedBuildingIds.Contains(building.Id))
            .Select(building => new { building.Id, building.CompanyId, building.City.CurrencyCode })
            .ToListAsync();
        var buildingCurrencies = buildings.ToDictionary(building => building.Id, building => building.CurrencyCode);
        var byCompany = buildings.ToLookup(building => building.CompanyId, building => building.CurrencyCode);

        return entries.ToDictionary(entry => entry.Id, entry =>
            entry.BankAccountId is { } accountId && accountCurrencies.TryGetValue(accountId, out var ofAccount)
                ? ofAccount
                : entry.BuildingId is { } buildingId && buildingCurrencies.TryGetValue(buildingId, out var ofBuilding)
                    ? ofBuilding
                    : CompanyCurrency(byCompany[entry.CompanyId]));
    }

    /// <summary>An amount in another currency at the exchange rate; unchanged when it is already in it.</summary>
    public static decimal Convert(decimal amount, string from, string to, IReadOnlyDictionary<string, decimal> rates)
        => string.Equals(from, to, StringComparison.OrdinalIgnoreCase)
            ? amount
            : decimal.Round(FxRateHelper.ConvertAmount(amount, from, to, rates), 4, MidpointRounding.AwayFromZero);

    /// <summary>Copies of the ledger rows with their amounts in USD.</summary>
    public static async Task<List<LedgerEntry>> InUsdAsync(
        AppDbContext db,
        IReadOnlyCollection<LedgerEntry> entries,
        IReadOnlyDictionary<string, decimal> rates)
    {
        var currencies = await RowCurrenciesAsync(db, entries);
        return entries.Select(entry => new LedgerEntry
        {
            Id = entry.Id,
            CompanyId = entry.CompanyId,
            Category = entry.Category,
            RecordedAtTick = entry.RecordedAtTick,
            Amount = ToUsd(entry.Amount, currencies[entry.Id], rates),
        }).ToList();
    }

    /// <summary>The accounts that can pay, in the order they are drained: everyday accounts before a bank's own capital.</summary>
    private static IEnumerable<BankAccount> PayingAccounts(
        IEnumerable<BankAccount> accounts,
        IReadOnlyDictionary<string, decimal> rates)
        => accounts.Where(account => account.ClosedAtUtc is null && !account.IsCustomerDeposit)
            .OrderBy(account => account.IsBaseCapitalDeposit)
            .ThenBy(account => account.IsBankDeposit)
            .ThenByDescending(account => ToUsd(account.Balance, account.CurrencyCode, rates));

    public static decimal BalanceUsd(IEnumerable<BankAccount> accounts, IReadOnlyDictionary<string, decimal> rates)
        => PayingAccounts(accounts, rates).Sum(account => ToUsd(account.Balance, account.CurrencyCode, rates));

    /// <summary>
    /// Takes up to <paramref name="amountUsd"/> from the accounts. Returns what each one paid, in its own currency.
    /// </summary>
    public static IReadOnlyList<(BankAccount Account, decimal Amount)> DebitUsd(
        IEnumerable<BankAccount> accounts,
        decimal amountUsd,
        IReadOnlyDictionary<string, decimal> rates)
    {
        var paid = new List<(BankAccount, decimal)>();
        var remaining = amountUsd;
        var rounding = 0m;
        foreach (var account in PayingAccounts(accounts, rates).ToList())
        {
            // What rounding the last account's amount left over is not taken from the next one.
            if (remaining <= rounding)
            {
                break;
            }

            var amount = Math.Min(account.Balance, FromUsd(remaining, account.CurrencyCode, rates));
            if (amount <= 0m)
            {
                continue;
            }

            account.Balance -= amount;
            account.ConcurrencyToken = Guid.NewGuid();
            remaining -= ToUsd(amount, account.CurrencyCode, rates);
            rounding = ToUsd(0.005m, account.CurrencyCode, rates);
            paid.Add((account, amount));
        }

        return paid;
    }

    /// <summary>Pays <paramref name="amountUsd"/> into the company's main everyday account, in its currency.</summary>
    public static (BankAccount Account, decimal Amount)? CreditUsd(
        IEnumerable<BankAccount> accounts,
        decimal amountUsd,
        IReadOnlyDictionary<string, decimal> rates)
    {
        var account = PayingAccounts(accounts, rates).FirstOrDefault();
        if (account is null)
        {
            return null;
        }

        var amount = FromUsd(amountUsd, account.CurrencyCode, rates);
        account.Balance += amount;
        account.ConcurrencyToken = Guid.NewGuid();
        return (account, amount);
    }

    /// <summary>
    /// Withdraws from the company's deposits, currency by currency, what a charge in USD that may be paid in part is short
    /// of. Returns the accounts paid into.
    /// </summary>
    public static async Task<IReadOnlyList<BankAccount>> CoverFromDepositsAsync(
        AppDbContext db,
        Guid companyId,
        decimal shortfallUsd,
        long tick,
        IReadOnlyDictionary<string, decimal> rates,
        CancellationToken cancellationToken = default)
    {
        var paidInto = new List<BankAccount>();
        if (shortfallUsd <= 0m)
        {
            return paidInto;
        }

        var deposits = await db.BankAccounts
            .Where(account => account.CompanyId == companyId && account.ClosedAtUtc == null && account.BankBuildingId != null)
            .ToListAsync(cancellationToken);
        // Cheapest first across all currencies, so the player keeps the deposits that earn the most.
        var held = deposits.Where(account => account.IsCustomerDeposit && account.Balance > 0m)
            .OrderBy(account => account.DepositInterestRatePercent ?? 0m)
            .ThenByDescending(account => ToUsd(account.Balance, account.CurrencyCode, rates))
            .Select(account => (account.CurrencyCode, account.Balance))
            .ToList();

        foreach (var (currencyCode, balance) in held)
        {
            var amount = Math.Min(balance, FromUsd(shortfallUsd, currencyCode, rates));
            if (amount <= 0m)
            {
                break;
            }

            paidInto.AddRange(await CustomerDeposits.CoverShortfallAsync(
                db, companyId, amount, tick, currencyCode, cancellationToken: cancellationToken));
            shortfallUsd -= ToUsd(amount, currencyCode, rates);
        }

        return paidInto;
    }
}
