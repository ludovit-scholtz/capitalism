using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// Money in a customer deposit is lent to the bank. Charges never take it directly: it is withdrawn first, the bank
/// paying the cash and lowering its deposit total.
/// </summary>
public static partial class CustomerDeposits
{
    /// <summary>A shortfall worth less than this is borrowed, so that cents do not add forex rows every tick.</summary>
    private const decimal SmallestOwnConversionUsd = 10m;

    /// <summary>
    /// Withdraws up to <paramref name="shortfall"/> of the company's deposits so that a charge it cannot avoid can be paid,
    /// cheapest deposits first. The money lands in <paramref name="into"/>, or in the company's ordinary account of the
    /// deposit's currency, which is opened if missing. Returns the accounts paid into.
    /// With <paramref name="convertOwnCurrencies"/>, a deposit at the company's own bank is paid out of the company's other
    /// currencies before the central bank lends. Only for a charge in one currency: a charge counted across currencies
    /// already had them, and converting would add nothing to it.
    /// </summary>
    public static async Task<IReadOnlyList<BankAccount>> CoverShortfallAsync(
        AppDbContext db,
        Guid companyId,
        decimal shortfall,
        long tick,
        string? currencyCode = null,
        BankAccount? into = null,
        bool convertOwnCurrencies = false,
        CancellationToken cancellationToken = default)
    {
        var paidInto = new List<BankAccount>();
        if (shortfall <= 0m)
        {
            return paidInto;
        }

        currencyCode = into?.CurrencyCode ?? currencyCode;
        var accounts = await db.BankAccounts
            .Where(account => account.CompanyId == companyId && account.ClosedAtUtc == null)
            .ToListAsync(cancellationToken);
        var deposits = accounts
            .Where(account => account.IsCustomerDeposit && account.Balance > 0m
                && (currencyCode is null || account.CurrencyCode == currencyCode))
            .OrderBy(account => account.DepositInterestRatePercent ?? 0m)
            .ThenByDescending(account => account.Balance)
            .ToList();

        foreach (var deposit in deposits)
        {
            if (shortfall <= 0m)
            {
                break;
            }

            // Whole cents, as deposits are kept.
            var amount = Math.Min(deposit.Balance, Math.Ceiling(shortfall * 100m) / 100m);
            var bank = await db.Buildings.SingleAsync(building => building.Id == deposit.BankBuildingId, cancellationToken);
            var target = into ?? CompanyBankingService.FindPreferredAccount(
                    accounts.Concat(paidInto).Distinct().Where(account => !account.IsBaseCapitalDeposit), deposit.CurrencyCode)
                ?? await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(db, companyId, deposit.CurrencyCode, cancellationToken);
            var depositorName = await db.Companies.Where(company => company.Id == companyId)
                .Select(company => company.Name).SingleAsync(cancellationToken);

            // The cash of the company's own bank is already among its accounts and did not cover the charge, so paying from
            // it would add nothing. What it holds in other currencies would, and the central bank lends only the rest.
            var ownBank = bank.CompanyId == companyId;
            var converted = ownBank && convertOwnCurrencies
                ? await ConvertOwnCurrenciesAsync(db, companyId, accounts, deposit, amount, tick, cancellationToken)
                : default;
            if (converted.Account is not null && !paidInto.Contains(converted.Account))
            {
                paidInto.Add(converted.Account);
            }

            await PayFromBankAsync(
                db, bank, deposit, amount, tick, depositorName, cancellationToken, useBankCash: !ownBank,
                ownCash: converted.Account is null ? null : converted);
            deposit.Balance -= amount;
            deposit.ConcurrencyToken = Guid.NewGuid();
            // An emptied deposit that orders still settle on stays open for what they return.
            if (deposit.Balance <= 0m && !await StockLimitOrderMatchingService.HasOpenOrdersAsync(db, deposit.Id))
            {
                deposit.ClosedAtTick = tick;
                deposit.ClosedAtUtc = DateTime.UtcNow;
            }

            target.Balance += amount;
            target.ConcurrencyToken = Guid.NewGuid();
            shortfall -= amount;
            paidInto.Add(target);

            var description = $"Automatic withdrawal from {bank.Name} to cover a payment";
            db.LedgerEntries.Add(Row(companyId, bank.Id, deposit.Id, LedgerCategory.BankAccountTransferOut, -amount, description, tick));
            db.LedgerEntries.Add(Row(companyId, bank.Id, target.Id, LedgerCategory.DepositWithdrawn, amount, description, tick));
        }

        return paidInto;
    }

    /// <summary>
    /// Converts idle money only: a currency the company has a building, loan or supply contract in is left for their charges, some of
    /// which may come later in the same tick.
    /// </summary>
    private static async Task<(BankAccount? Account, decimal Received)> ConvertOwnCurrenciesAsync(
        AppDbContext db, Guid companyId, IReadOnlyCollection<BankAccount> accounts, BankAccount deposit, decimal amount,
        long tick, CancellationToken cancellationToken)
    {
        var ordinary = accounts.Where(account => !account.IsCustomerDeposit && !account.IsBaseCapitalDeposit).ToList();
        // An overdraft would swallow what is converted, at a fee and without paying the charge: such a shortfall is borrowed.
        if (ordinary.Any(account => account.CurrencyCode == deposit.CurrencyCode && account.Balance < 0m)
            || !ordinary.Any(account => account.Balance > 0m && account.CurrencyCode != deposit.CurrencyCode))
        {
            return default;
        }

        var rates = await CompanyMoney.LoadRatesAsync(db);
        // Both ways round: cents to cover, or only cents to convert, are not worth a pair of forex rows.
        if (CompanyMoney.ToUsd(amount, deposit.CurrencyCode, rates) < SmallestOwnConversionUsd)
        {
            return default;
        }

        var buildings = await db.Buildings
            .Where(building => building.CompanyId == companyId && building.DestroyedAtUtc == null)
            .Select(building => new { building.City.CurrencyCode, building.BankAccountId })
            .ToListAsync(cancellationToken);
        // A building in a currency the company has no account in pays from whichever account it can: all may be needed.
        if (buildings.Any(building => !ordinary.Any(account => account.CurrencyCode == building.CurrencyCode)))
        {
            return default;
        }
        var loanCurrencies = await db.Loans
            .Where(loan => loan.BorrowerCompanyId == companyId
                && (loan.Status == LoanStatus.Active || loan.Status == LoanStatus.Overdue))
            .Select(loan => loan.BankBuilding.City.CurrencyCode)
            .ToListAsync(cancellationToken);
        // A contract is paid in the seller's currency, wherever the buyer's own buildings are.
        var contractCurrencies = await db.SupplyContracts
            .Where(contract => contract.BuyerCompanyId == companyId
                && (contract.Status == SupplyContractStatus.Active || contract.Status == SupplyContractStatus.Pending))
            .Select(contract => contract.CurrencyCode)
            .ToListAsync(cancellationToken);
        var assigned = buildings.Select(building => building.BankAccountId).ToHashSet();
        var inUse = buildings.Select(building => building.CurrencyCode)
            .Concat(loanCurrencies)
            .Concat(contractCurrencies)
            .Concat(ordinary.Where(account => assigned.Contains(account.Id)).Select(account => account.CurrencyCode))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var idle = ordinary
            .Where(account => account.Balance > 0m && account.CurrencyCode != deposit.CurrencyCode
                && !inUse.Contains(account.CurrencyCode))
            .ToList();
        if (idle.Sum(account => CompanyMoney.ToUsd(account.Balance, account.CurrencyCode, rates)) < SmallestOwnConversionUsd)
        {
            return default;
        }

        return await BankCurrencyCover.ConvertAsync(
            db, companyId, idle, deposit.CurrencyCode, amount, rates, tick, cancellationToken);
    }

    private static LedgerEntry Row(Guid companyId, Guid bankId, Guid accountId, string category, decimal amount, string description, long tick)
        => new()
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            BuildingId = bankId,
            BankAccountId = accountId,
            Category = category,
            Description = description,
            Amount = amount,
            RecordedAtTick = tick,
            RecordedAtUtc = DateTime.UtcNow,
        };

    /// <summary>
    /// The bank pays out money leaving a deposit, borrowing from the central bank what its cash does not cover.
    /// Call it before the receiving account is credited, so the bank cannot pay with the money being received.
    /// </summary>
    public static async Task PayFromBankAsync(
        AppDbContext db,
        Building bank,
        BankAccount deposit,
        decimal amount,
        long tick,
        string customerName,
        CancellationToken cancellationToken,
        bool useBankCash = true,
        bool midTick = false,
        (BankAccount? Account, decimal Received)? ownCash = null)
    {
        if (amount <= 0m)
        {
            return;
        }

        // Money the bank company has deposited elsewhere is not cash: that bank would not learn it was spent.
        // Capital locked in another bank of the company is not this bank's to pay with either, and an owner taking out
        // their own deposit must not get this bank's capital back through it.
        var ownDeposit = deposit.CompanyId == bank.CompanyId;
        var bankAccounts = (await db.BankAccounts
                .Where(account => account.CompanyId == bank.CompanyId && account.ClosedAtUtc == null)
                .ToListAsync(cancellationToken))
            // An account the running tick has opened, such as for a liquidation surplus, is not in the database yet.
            .Concat(midTick
                ? db.ChangeTracker.Entries<BankAccount>()
                    .Where(entry => entry.State == EntityState.Added && entry.Entity.CompanyId == bank.CompanyId)
                    .Select(entry => entry.Entity)
                    .ToList()
                : [])
            .Where(account => !account.IsCustomerDeposit && (!account.IsBaseCapitalDeposit || (account.BankBuildingId == bank.Id && !ownDeposit)))
            .ToList();
        if (useBankCash)
        {
            // Base capital is the last resort, and an overdraft has to be filled too.
            var shortOfCurrency = amount - CompanyBankingService.GetOrdinaryBalance(bankAccounts, deposit.CurrencyCode);
            var credited = shortOfCurrency <= 0m
                ? null
                : (await BankCurrencyCover.ConvertAsync(
                    db, bank.CompanyId, bankAccounts, deposit.CurrencyCode, shortOfCurrency,
                    await CompanyMoney.LoadRatesAsync(db), tick, cancellationToken)).Account;
            if (credited is not null && !bankAccounts.Contains(credited))
            {
                bankAccounts.Add(credited);
            }
        }

        // Only cash in the deposit's currency can be paid out, its own or just converted; the central bank covers the rest.
        var actualBankPay = useBankCash
            ? Math.Min(amount, Math.Max(0m, CompanyBankingService.GetAvailableBalance(bankAccounts, deposit.CurrencyCode, deposit.Id)))
            : Math.Min(amount, Math.Min(ownCash?.Received ?? 0m, Math.Max(0m, ownCash?.Account?.Balance ?? 0m)));
        var centralBankCoverage = amount - actualBankPay;

        // A deposit at the company's own bank is not cash the bank can pay itself from.
        var paidFrom = CompanyBankingService.DebitByAccount(
            // Just converted money leaves from where it arrived; other cash of the company stays.
            ownCash?.Account is { } arrivedIn ? [arrivedIn] : bankAccounts, actualBankPay, amount, deposit.CurrencyCode,
            (CompanyBankingService.FindPreferredAccount(bankAccounts, deposit.CurrencyCode, deposit.Id)
                ?? CompanyBankingService.FindAnyPreferredAccount(bankAccounts, deposit.Id))?.Id, deposit.Id);
        // Some older balances were never counted in the total, which must not go negative for them.
        bank.TotalDeposits = Math.Max(0m, bank.TotalDeposits - amount);

        if (centralBankCoverage > 0m)
        {
            // Central bank injects the shortfall directly — bank owes it back
            bank.CentralBankDebt += centralBankCoverage;
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = bank.CompanyId,
                BuildingId = bank.Id,
                BankAccountId = paidFrom[0].AccountId,
                Category = LedgerCategory.CentralBankBorrow,
                Description = $"Central bank emergency funding covering withdrawal shortfall of {centralBankCoverage:C0}",
                Amount = centralBankCoverage,
                RecordedAtTick = tick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }

        // The whole payout, also the part the central bank funds: that part is booked as money coming in above.
        foreach (var share in paidFrom)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = bank.CompanyId,
                BuildingId = bank.Id,
                BankAccountId = share.AccountId,
                Category = LedgerCategory.BankAccountTransferOut,
                Description = $"Customer withdrawal paid to {customerName}",
                Amount = -share.Amount,
                RecordedAtTick = tick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }
}
