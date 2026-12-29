using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>What a removed bank owner's cash still owes the bank's customers goes to the government with the bank.</summary>
public sealed partial class PlayerAccountPurgeService
{
    /// <summary>
    /// Customers' deposits were paid into the owner's accounts, which the purge deletes. The government now owes those
    /// deposits, so it takes over that much of the owner's cash in the same currency, as far as there is any. Ordinary
    /// accounts at the bank pass to the government with it, so what they hold already counts.
    /// </summary>
    private async Task HandOverDepositCashAsync(
        Guid playerId,
        IReadOnlyCollection<Building> bankBuildings,
        IReadOnlySet<Guid> companyIds,
        Guid? governmentCompanyId,
        CancellationToken cancellationToken)
    {
        if (bankBuildings.Count == 0 || governmentCompanyId is null)
        {
            return;
        }

        var bankIds = bankBuildings.Select(building => building.Id).ToList();
        var accountsAtBanks = await db.BankAccounts
            .Where(account => account.BankBuildingId != null && bankIds.Contains(account.BankBuildingId.Value)
                && account.ClosedAtUtc == null)
            .ToListAsync(cancellationToken);
        bool IsPurged(BankAccount account)
            => account.CompanyId is { } owner ? companyIds.Contains(owner) : account.PlayerId == playerId;
        var owedDeposits = accountsAtBanks
            .GroupBy(account => (BankId: account.BankBuildingId!.Value, account.CurrencyCode))
            .Select(group => (group.Key.BankId, group.Key.CurrencyCode, Amount:
                group.Where(account => account.IsBankDeposit && !account.IsBaseCapitalDeposit && !IsPurged(account))
                    .Sum(account => account.Balance)
                - group.Where(account => !account.IsBankDeposit && IsPurged(account)).Sum(account => account.Balance)))
            .ToList();

        var ownerAccounts = await db.BankAccounts
            .Where(account => account.CompanyId != null && companyIds.Contains(account.CompanyId.Value)
                && account.ClosedAtUtc == null)
            .ToListAsync(cancellationToken);
        // Accounts at these banks pass over anyway, and deposits elsewhere are not spendable cash. Money reserved by
        // open buy orders counts: the purge removes the orders and would drop it with the account.
        var spendable = ownerAccounts
            .Where(account => !account.IsBankDeposit
                && !(account.BankBuildingId is { } bankId && bankIds.Contains(bankId)))
            .ToList();
        var spendableIds = spendable.Select(account => account.Id).ToList();
        var reserved = (await db.LimitOrders.AsNoTracking()
                .Where(order => spendableIds.Contains(order.SettlementBankAccountId) && order.ReservedCashRemaining > 0m)
                .Select(order => new { order.SettlementBankAccountId, order.ReservedCashRemaining })
                .ToListAsync(cancellationToken))
            .ToLookup(order => order.SettlementBankAccountId, order => order.ReservedCashRemaining);
        var cash = spendable
            .GroupBy(account => account.CurrencyCode)
            .ToDictionary(group => group.Key, group => group.Sum(account => account.Balance + reserved[account.Id].Sum()));
        // Money held in pending building offers is the owner's cash too, whichever account it came from.
        var offered = await db.BuildingSaleOffers.AsNoTracking()
            .Where(offer => companyIds.Contains(offer.BuyerCompanyId) && offer.Status == BuildingSaleOfferStatus.Pending)
            .Select(offer => new { offer.EscrowCurrencyCode, offer.EscrowAmount })
            .ToListAsync(cancellationToken);
        foreach (var offer in offered)
        {
            cash[offer.EscrowCurrencyCode] = cash.GetValueOrDefault(offer.EscrowCurrencyCode) + offer.EscrowAmount;
        }

        var currentTick = await db.GameStates.AsNoTracking().Select(state => state.CurrentTick)
            .FirstOrDefaultDeterministicAsync(cancellationToken);
        var rates = await CompanyMoney.LoadRatesAsync(db);
        var stillOwed = owedDeposits
            .Select(item =>
            {
                // Cash in the deposit's own currency goes first.
                var amount = Math.Max(0m, Math.Min(item.Amount, cash.GetValueOrDefault(item.CurrencyCode)));
                cash[item.CurrencyCode] = cash.GetValueOrDefault(item.CurrencyCode) - amount;
                return (item.BankId, item.CurrencyCode, item.Amount, Paid: amount);
            })
            .ToList();
        foreach (var (bankId, currencyCode, owed, paid) in stillOwed)
        {
            var amount = paid + TakeOtherCurrencies(cash, currencyCode, owed - paid, rates);
            if (amount <= 0m)
            {
                continue;
            }

            // An ordinary account: money paid into one of the government's own deposits would miss that bank's total.
            var destination = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(
                db, governmentCompanyId.Value, currencyCode, cancellationToken);

            destination.Balance += amount;
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = governmentCompanyId.Value,
                BuildingId = bankId,
                BankAccountId = destination.Id,
                Category = LedgerCategory.BankAccountTransferIn,
                Description = "Customer deposits taken over from a removed bank owner",
                Amount = amount,
                RecordedAtTick = currentTick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }

    /// <summary>What the owner's cash in other currencies covers of a shortfall, at the exchange rate; taken from it.</summary>
    private static decimal TakeOtherCurrencies(
        Dictionary<string, decimal> cash, string currencyCode, decimal shortfall, IReadOnlyDictionary<string, decimal> rates)
    {
        var covered = 0m;
        foreach (var other in cash.Keys.Where(code => code != currencyCode).ToList())
        {
            var worth = Math.Floor(FxRateHelper.ConvertAmount(cash[other], other, currencyCode, rates) * 100m) / 100m;
            var take = Math.Min(shortfall - covered, worth);
            if (take <= 0m)
            {
                continue;
            }

            cash[other] -= take == worth
                ? cash[other]
                : Math.Min(cash[other], FxRateHelper.ConvertAmount(take, currencyCode, other, rates));
            covered += take;
        }

        return covered;
    }
}
