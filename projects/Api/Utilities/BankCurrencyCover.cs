using Api.Data;
using Api.Data.Entities;

namespace Api.Utilities;

/// <summary>
/// A bank short of one currency converts what its company holds in others before it borrows: at the exchange rate and
/// without a fee, so it pays no central bank interest on money it has.
/// </summary>
public static class BankCurrencyCover
{
    /// <summary>At least this much is converted at once, so cents of interest do not convert cents of another currency.</summary>
    private const decimal MinimumLotUsd = 100m;

    /// <summary>
    /// Converts enough of <paramref name="accounts"/>' other currencies to add <paramref name="needed"/> to the currency,
    /// or as much as they hold. Deposits are never touched. Returns the account credited, or null when nothing was.
    /// </summary>
    public static async Task<BankAccount?> ConvertAsync(
        AppDbContext db,
        Guid companyId,
        IReadOnlyCollection<BankAccount> accounts,
        string currencyCode,
        decimal needed,
        IReadOnlyDictionary<string, decimal> rates,
        long tick,
        CancellationToken cancellationToken = default)
    {
        if (needed <= 0m)
        {
            return null;
        }

        needed = Math.Ceiling(needed * 100m) / 100m;
        var wanted = Math.Max(needed, CompanyMoney.FromUsd(MinimumLotUsd, currencyCode, rates));
        var sources = accounts
            .Where(account => !account.IsBankDeposit && account.ClosedAtUtc == null && account.Balance > 0m
                && !string.Equals(account.CurrencyCode, currencyCode, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(account => CompanyMoney.ToUsd(account.Balance, account.CurrencyCode, rates))
            .ToList();

        BankAccount? target = null;
        var converted = 0m;
        foreach (var source in sources)
        {
            if (converted >= needed)
            {
                break;
            }

            var worth = Math.Floor(FxRateHelper.ConvertAmount(source.Balance, source.CurrencyCode, currencyCode, rates) * 100m) / 100m;
            var take = Math.Min(wanted - converted, worth);
            if (take <= 0m)
            {
                continue;
            }

            var cost = take == worth
                ? source.Balance
                : Math.Min(source.Balance, Math.Ceiling(
                    FxRateHelper.ConvertAmount(take, currencyCode, source.CurrencyCode, rates) * 100m) / 100m);
            target ??= await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(
                db, companyId, currencyCode, cancellationToken);
            source.Balance -= cost;
            source.ConcurrencyToken = Guid.NewGuid();
            target.Balance += take;
            target.ConcurrencyToken = Guid.NewGuid();
            converted += take;

            var description = $"{source.CurrencyCode} converted to {currencyCode} for a bank payment";
            db.LedgerEntries.Add(Row(companyId, source.Id, LedgerCategory.ForexSwapOut, -cost, description, tick));
            db.LedgerEntries.Add(Row(companyId, target.Id, LedgerCategory.ForexSwapIn, take, description, tick));
        }

        return target;
    }

    private static LedgerEntry Row(Guid companyId, Guid accountId, string category, decimal amount, string description, long tick)
        => new()
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            BankAccountId = accountId,
            Category = category,
            Description = description,
            Amount = amount,
            RecordedAtTick = tick,
            RecordedAtUtc = DateTime.UtcNow,
        };
}
