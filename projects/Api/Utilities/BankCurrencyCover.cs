using Api.Data;
using Api.Data.Entities;
using Api.Engine;

namespace Api.Utilities;

/// <summary>
/// A bank short of one currency converts what its company holds in others before it borrows: at the exchange rate and
/// for the usual forex fee, so it pays no central bank interest on money it has.
/// </summary>
public static class BankCurrencyCover
{
    /// <summary>
    /// Converts enough of <paramref name="accounts"/>' other currencies to add <paramref name="needed"/> to the currency,
    /// or as much as they hold. Deposits are never touched. Returns the account credited, or null when nothing was, and
    /// how much it received.
    /// </summary>
    public static async Task<(BankAccount? Account, decimal Received)> ConvertAsync(
        AppDbContext db,
        Guid companyId,
        IReadOnlyCollection<BankAccount> accounts,
        string currencyCode,
        decimal needed,
        IReadOnlyDictionary<string, decimal> rates,
        long tick,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<Guid, decimal>? keep = null)
    {
        if (needed <= 0m)
        {
            return (null, 0m);
        }

        needed = Math.Ceiling(needed * 100m) / 100m;
        var afterFee = 1m - GameConstants.ForexFeePercent / 100m;
        var sources = accounts
            .Where(account => !account.IsBankDeposit && account.ClosedAtUtc == null && Spare(account) > 0m
                && !string.Equals(account.CurrencyCode, currencyCode, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(account => CompanyMoney.ToUsd(Spare(account), account.CurrencyCode, rates))
            .ToList();

        BankAccount? target = null;
        var converted = 0m;
        foreach (var source in sources)
        {
            if (converted >= needed)
            {
                break;
            }

            var worth = Math.Floor(FxRateHelper.ConvertAmount(Spare(source) * afterFee, source.CurrencyCode, currencyCode, rates) * 100m) / 100m;
            var take = Math.Min(needed - converted, worth);
            if (take <= 0m)
            {
                continue;
            }

            var cost = take == worth
                ? Spare(source)
                : Math.Min(Spare(source), Math.Ceiling(
                    FxRateHelper.ConvertAmount(take, currencyCode, source.CurrencyCode, rates) / afterFee * 100m) / 100m);
            target ??= await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(
                db, companyId, currencyCode, cancellationToken);
            // A source cent can be worth many cents of the target: all of it arrives.
            var received = Math.Floor(
                FxRateHelper.ConvertAmount(cost * afterFee, source.CurrencyCode, currencyCode, rates) * 100m) / 100m;
            source.Balance -= cost;
            source.ConcurrencyToken = Guid.NewGuid();
            target.Balance += received;
            target.ConcurrencyToken = Guid.NewGuid();
            converted += received;

            var description = $"{source.CurrencyCode} converted to {currencyCode} for a bank payment";
            db.LedgerEntries.Add(Row(companyId, source.Id, LedgerCategory.ForexSwapOut, -cost, description, tick));
            db.LedgerEntries.Add(Row(companyId, target.Id, LedgerCategory.ForexSwapIn, received, description, tick));
        }

        return (target, converted);

        // What may be taken from an account: its balance, less what the caller wants kept there.
        decimal Spare(BankAccount account) => account.Balance - (keep?.GetValueOrDefault(account.Id) ?? 0m);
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
