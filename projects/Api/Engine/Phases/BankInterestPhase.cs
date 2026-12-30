using Api.Data.Entities;
using Api.Types;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine.Phases;

/// <summary>
/// Processes bank deposit interest payments each tick.
///
/// For each active deposit in each bank building:
///   - Applies any pending deposit rate change when its effective tick is reached (uniform across all deposits)
///   - Calculates the per-tick interest: amount × (rate / 100) / TicksPerYear
///   - Transfers interest from the bank company's cash to the depositor company's ordinary account; the deposit keeps the principal
///   - Writes ledger entries for both sides
///
/// If a bank lacks sufficient cash to pay interest (illiquid), the central bank
/// provides emergency funding: the shortfall is added to Building.CentralBankDebt
/// and the depositor is still paid in full.
///
/// Central-bank debt incurs variable interest (2–5% p.a.) charged to the bank each tick.
/// If the bank later has surplus cash, it automatically repays central-bank debt first.
///
/// Order: 960 (after LoanRepayment at 950, before Tax at 1000)
/// </summary>
public sealed class BankInterestPhase : ITickPhase
{
    public string Name => "BankInterest";

    /// <summary>Runs after loan repayments so the bank's cash balance reflects incoming payments before paying out interest.</summary>
    public int Order => 960;

    public async Task ProcessAsync(TickContext context)
    {
        // Load all active deposits grouped by bank building.
        var deposits = await context.Db.BankAccounts
            .Where(d => d.BankBuildingId != null && d.ClosedAtUtc == null && d.Balance > 0m)
            .Include(d => d.BankBuilding)
            .ToListAsync();

        // Load bank buildings with outstanding central-bank debt for interest charging
        var bankBuildings = await context.Db.Buildings
            // A bank closed for new business still owes the central bank and applies the rate its owner set.
            .Where(b => b.Type == BuildingType.Bank
                && (b.BaseCapitalDeposited || b.CentralBankDebt > 0m || b.PendingDepositInterestRatePercent != null))
            .ToListAsync();

        if (deposits.Count == 0 && bankBuildings.Count == 0)
            return;

        // Compute central-bank rate (shared across all banks this tick)
        var borrowingBankCount = bankBuildings.Count(b => b.CentralBankDebt > 0m && b.DestroyedAtUtc == null);
        const decimal minCbRate = 2m;
        const decimal maxCbRate = 5m;
        const int maxBanksForMaxRate = 5;
        var centralBankRatePercent = minCbRate + (maxCbRate - minCbRate) * Math.Min(1m, (decimal)borrowingBankCount / maxBanksForMaxRate);

        // Group deposits by bank building for efficient per-bank cash checks.
        var depositsByBank = deposits
            .GroupBy(d => d.BankBuildingId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        // ── Apply pending deposit rate changes ────────────────────────────────
        // Load all un-applied rate change records whose effective tick has arrived.
        var dueRateChanges = await context.Db.BankDepositRateHistories
            .Where(h => !h.IsApplied && h.EffectiveTick <= context.CurrentTick)
            .ToListAsync();

        foreach (var rateChange in dueRateChanges)
        {
            // Every open deposit, emptied ones included: money added later must earn the current rate.
            var bankDeposits = await context.Db.BankAccounts
                .Where(d => d.BankBuildingId == rateChange.BankBuildingId && d.ClosedAtUtc == null
                    && d.DepositedAtTick != null && !d.IsBaseCapitalDeposit)
                .ToListAsync();
            foreach (var deposit in bankDeposits)
            {
                deposit.DepositInterestRatePercent = rateChange.NewRatePercent;
            }

            var affected = bankDeposits.Count;

            rateChange.AffectedDepositCount = affected;
            rateChange.IsApplied = true;

            // Update the building's current rate and clear pending fields
            var rateBank = bankBuildings.FirstOrDefault(b => b.Id == rateChange.BankBuildingId);
            if (rateBank is not null)
            {
                rateBank.DepositInterestRatePercent = rateChange.NewRatePercent;
                rateBank.PendingDepositInterestRatePercent = null;
                rateBank.PendingDepositRateEffectiveTick = null;
            }
        }

        foreach (var (bankBuildingId, bankDeposits) in depositsByBank)
        {
            if (!context.BuildingsById.TryGetValue(bankBuildingId, out var bank))
                continue;

            if (!context.CompaniesById.TryGetValue(bank.CompanyId, out var bankCompany))
                continue;

            foreach (var deposit in bankDeposits)
            {
                // Skip all deposits from the bank's own company — the founder/owner does not
                // earn deposit interest on their own bank (base-capital or otherwise).
                if (deposit.CompanyId == bank.CompanyId)
                    continue;

                if (!deposit.CompanyId.HasValue || !context.CompaniesById.TryGetValue(deposit.CompanyId.Value, out var depositor))
                    continue;

                // Per-tick interest = annual_rate% * amount / TicksPerYear
                var annualRate = (deposit.DepositInterestRatePercent ?? 0m) / 100m;
                var interestThisTick = CentsForTick(deposit.Balance * annualRate / GameConstants.TicksPerYear, context.CurrentTick);

                if (interestThisTick <= 0m)
                    continue;

                // Pay what the bank can from own cash; central bank covers the rest
                var bankAccounts = context.GetCompanyBankAccounts(bankCompany.Id);
                await ConvertForPaymentAsync(context, bankCompany.Id, deposit.CurrencyCode, interestThisTick);
                var actualPaid = Math.Min(interestThisTick, Math.Max(0m, CompanyBankingService.GetAvailableBalance(bankAccounts, deposit.CurrencyCode)));
                var shortfall = interestThisTick - actualPaid;

                var paidFrom = CompanyBankingService.DebitByAccount(
                    bankAccounts, actualPaid, interestThisTick, deposit.CurrencyCode,
                    context.GetCompanyFundingAccount(bank.CompanyId, deposit.CurrencyCode)?.Id);

                // Paid out, not added to the deposit: the deposit holds the principal the bank still owes, and the bank
                // pays each interest once.
                var receiving = await ReceivingAccountAsync(context, depositor.Id, deposit.CurrencyCode);
                receiving.Balance += interestThisTick;
                deposit.TotalInterestPaid += interestThisTick;

                if (shortfall > 0m)
                {
                    // Bank is illiquid: the central bank covers the shortfall, recorded before the expense it funds.
                    bank.CentralBankDebt += shortfall;
                    context.Db.LedgerEntries.Add(new LedgerEntry
                    {
                        Id = Guid.NewGuid(),
                        CompanyId = bank.CompanyId,
                        BuildingId = bank.Id,
                        BankAccountId = paidFrom[0].AccountId,
                        Category = LedgerCategory.CentralBankBorrow,
                        Description = $"Central bank emergency funding for interest shortfall to {depositor.Name}",
                        Amount = shortfall,
                        RecordedAtTick = context.CurrentTick,
                        RecordedAtUtc = DateTime.UtcNow,
                    });
                }

                // Ledger – bank pays deposit interest (expense)
                foreach (var share in paidFrom)
                {
                    context.Db.LedgerEntries.Add(new LedgerEntry
                    {
                        Id = Guid.NewGuid(),
                        CompanyId = bank.CompanyId,
                        BuildingId = bank.Id,
                        BankAccountId = share.AccountId,
                        Category = LedgerCategory.DepositInterestPaid,
                        Description = $"Deposit interest to {depositor.Name}",
                        Amount = -share.Amount,
                        RecordedAtTick = context.CurrentTick,
                        RecordedAtUtc = DateTime.UtcNow,
                    });
                }

                // Ledger – depositor receives interest (income)
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = depositor.Id,
                    BuildingId = bank.Id,
                    BankAccountId = receiving.Id,
                    Category = LedgerCategory.DepositInterestReceived,
                    Description = $"Deposit interest from {bank.Name}",
                    Amount = interestThisTick,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                });
            }
        }

        // ── Central-bank debt interest and auto-repayment ─────────────────────
        foreach (var bank in bankBuildings)
        {
            if (bank.CentralBankDebt <= 0m)
                continue;

            if (!context.CompaniesById.TryGetValue(bank.CompanyId, out var bankCompany))
                continue;

            // The debt is in the bank city's currency, so only cash in that currency pays it down.
            var debtCurrency = context.CitiesById.GetValueOrDefault(bank.CityId)?.CurrencyCode;
            var accounts = context.GetCompanyBankAccounts(bankCompany.Id);

            // Charge interest on central-bank debt each tick
            var cbInterest = CentsForTick(bank.CentralBankDebt * (centralBankRatePercent / 100m) / GameConstants.TicksPerYear, context.CurrentTick);

            if (cbInterest > 0m)
            {
                if (debtCurrency is not null)
                {
                    await ConvertForPaymentAsync(context, bankCompany.Id, debtCurrency, cbInterest);
                }

                // Interest compounds onto the debt if bank can't afford it
                var interestPaid = Math.Min(cbInterest, Math.Max(0m, CompanyBankingService.GetAvailableBalance(accounts, debtCurrency)));
                var interestFrom = CompanyBankingService.DebitByAccount(
                    accounts, interestPaid, cbInterest, debtCurrency, context.GetCompanyFundingAccount(bank.CompanyId, debtCurrency)?.Id);
                bank.CentralBankDebt += cbInterest - interestPaid; // unpaid interest compounds

                // The unpaid part is lent by the central bank, so no cash leaves the bank for it.
                if (cbInterest > interestPaid)
                {
                    context.Db.LedgerEntries.Add(new LedgerEntry
                    {
                        Id = Guid.NewGuid(),
                        CompanyId = bank.CompanyId,
                        BuildingId = bank.Id,
                        BankAccountId = interestFrom[0].AccountId,
                        Category = LedgerCategory.CentralBankBorrow,
                        Description = "Unpaid central bank interest added to the debt",
                        Amount = cbInterest - interestPaid,
                        RecordedAtTick = context.CurrentTick,
                        RecordedAtUtc = DateTime.UtcNow,
                    });
                }

                foreach (var share in interestFrom)
                {
                    context.Db.LedgerEntries.Add(new LedgerEntry
                    {
                        Id = Guid.NewGuid(),
                        CompanyId = bank.CompanyId,
                        BuildingId = bank.Id,
                        BankAccountId = share.AccountId,
                        Category = LedgerCategory.LoanInterestExpense,
                        Description = $"Central bank debt interest at {centralBankRatePercent:F2}% p.a.",
                        Amount = -share.Amount,
                        RecordedAtTick = context.CurrentTick,
                        RecordedAtUtc = DateTime.UtcNow,
                    });
                }
            }

            // Auto-repay central-bank debt with any surplus cash (above reserve requirement)
            // A ruin has no depositors left to keep a reserve for.
            var reserveNeeded = bank.DestroyedAtUtc == null ? bank.TotalDeposits * 0.10m : 0m;
            var surplusCash = CompanyBankingService.GetAvailableBalance(accounts, debtCurrency) - reserveNeeded;
            if (surplusCash > 0m && bank.CentralBankDebt > 0m)
            {
                var repayment = Math.Min(surplusCash, bank.CentralBankDebt);
                var repaidFrom = CompanyBankingService.DebitByAccount(
                    accounts, repayment, repayment, debtCurrency, context.GetCompanyFundingAccount(bank.CompanyId, debtCurrency)?.Id);
                bank.CentralBankDebt -= repayment;

                foreach (var share in repaidFrom)
                {
                    context.Db.LedgerEntries.Add(new LedgerEntry
                    {
                        Id = Guid.NewGuid(),
                        CompanyId = bank.CompanyId,
                        BuildingId = bank.Id,
                        BankAccountId = share.AccountId,
                        Category = LedgerCategory.CentralBankRepay,
                        Description = $"Automatic central bank debt repayment from surplus cash",
                        Amount = -share.Amount,
                        RecordedAtTick = context.CurrentTick,
                        RecordedAtUtc = DateTime.UtcNow,
                    });
                }
            }
        }
    }

    /// <summary>
    /// This tick's share of an amount that accrues every tick, in whole cents. Money is stored in cents, so rounding each
    /// tick alone would never pay an amount under half a cent; this pays the cent in the tick the running total reaches it.
    /// </summary>
    internal static decimal CentsForTick(decimal perTick, long tick) =>
        decimal.Round(perTick * tick, 2, MidpointRounding.ToZero) - decimal.Round(perTick * (tick - 1), 2, MidpointRounding.ToZero);

    /// <summary>Converts what the bank's company holds in other currencies when it is short for a payment.</summary>
    private static async Task ConvertForPaymentAsync(TickContext context, Guid companyId, string currencyCode, decimal payment)
    {
        var accounts = context.GetCompanyBankAccounts(companyId).ToList();
        // Base capital is the last resort, and an overdraft has to be filled too.
        var needed = payment - CompanyBankingService.GetOrdinaryBalance(accounts, currencyCode);
        var (credited, _) = await BankCurrencyCover.ConvertAsync(
            context.Db, companyId, accounts, currencyCode, needed, context.EurFxRates, context.CurrentTick);
        if (credited is not null)
        {
            context.BankAccountsById.TryAdd(credited.Id, credited);
        }
    }

    /// <summary>
    /// The depositor's ordinary account in the deposit's currency. One the player closed is opened again here: interest is
    /// income in that currency and is neither converted nor added to the deposit.
    /// </summary>
    private static async Task<BankAccount> ReceivingAccountAsync(TickContext context, Guid companyId, string currencyCode)
    {
        var ordinary = CompanyBankingService.FindPreferredAccount(
            context.GetCompanyBankAccounts(companyId).Where(account => !account.IsBankDeposit), currencyCode);
        if (ordinary is not null)
        {
            return ordinary;
        }

        var opened = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(context.Db, companyId, currencyCode);
        context.BankAccountsById.TryAdd(opened.Id, opened);
        return opened;
    }
}
