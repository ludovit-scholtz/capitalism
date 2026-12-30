using Api.Data.Entities;
using Api.Engine;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine.Phases;

/// <summary>
/// Processes scheduled loan repayments each tick.
/// For each active loan whose NextPaymentTick has been reached:
///   - If the borrower has sufficient cash, deduct the instalment (principal + interest split),
///     add the cash to the lender, and write ledger entries for both sides.
///   - If the borrower cannot cover the payment, record a missed payment, accumulate a penalty,
///     and set the loan status to OVERDUE or DEFAULTED.
/// When the final payment is made, mark the loan REPAID and free the offer's capacity.
/// </summary>
public sealed class LoanRepaymentPhase : ITickPhase
{
    public string Name => "LoanRepayment";

    /// <summary>Runs after operating costs but before tax, so companies pay debts from real cash.</summary>
    public int Order => 950;

    /// <summary>Penalty rate applied to the remaining principal on each missed payment (5%).</summary>
    private const decimal MissedPaymentPenaltyRate = 0.05m;

    /// <summary>Number of missed payments before the loan is considered DEFAULTED.</summary>
    private const int DefaultedMissedPaymentThreshold = 3;
    private const long ForeclosureWindowTicks = GameConstants.ForeclosureWindowTicks;

    public async Task ProcessAsync(TickContext context)
    {
        // Load loans with NextPaymentTick <= currentTick that are not yet fully repaid.
        var dueLoans = context.Db.Loans
            .Include(l => l.LoanOffer)
            .Where(l => l.NextPaymentTick <= context.CurrentTick
                && (l.Status == LoanStatus.Active || l.Status == LoanStatus.Overdue))
            .ToList();

        foreach (var loan in dueLoans)
        {
            if (!context.CompaniesById.TryGetValue(loan.BorrowerCompanyId, out var borrower))
                continue;
            if (!context.CompaniesById.TryGetValue(loan.LenderCompanyId, out var lender))
                continue;

            // Determine how many payments are due (handles tick-skipping edge cases).
            var paymentsDue = ComputePaymentsDue(loan, context.CurrentTick);

            for (var paymentIndex = 0; paymentIndex < paymentsDue; paymentIndex++)
            {
                var paymentTick = loan.NextPaymentTick;
                var isLastPayment = loan.PaymentsMade + 1 >= loan.TotalPayments;

                var interestPerPayment = ComputeTickInterest(loan);
                var principalPayment = ComputePrincipalForPayment(loan, isLastPayment);
                var totalPayment = principalPayment + interestPerPayment;

                await CoverInstalmentAsync(context, loan, borrower.Id, totalPayment);
                await EnsureLenderAccountAsync(context, loan, borrower.Id, lender.Id, totalPayment);
                ProcessSinglePayment(context, loan, borrower, lender, totalPayment, principalPayment, interestPerPayment, paymentTick, isLastPayment);

                // Stop processing further payments if the loan was closed or defaulted.
                if (loan.Status == LoanStatus.Repaid || loan.Status == LoanStatus.Defaulted)
                    break;
            }
        }
    }

    private static string LoanCurrencyOf(TickContext context, Loan loan)
        => context.BuildingsById.TryGetValue(loan.BankBuildingId, out var bank)
            && context.CitiesById.TryGetValue(bank.CityId, out var city)
            ? city.CurrencyCode
            : "EUR";

    private static BankAccount? SettlementAccountOf(TickContext context, Loan loan, Guid borrowerId, string currencyCode)
        => loan.BorrowerBankAccountId.HasValue
            && context.BankAccountsById.TryGetValue(loan.BorrowerBankAccountId.Value, out var configured)
            && !configured.IsCustomerDeposit
            && string.Equals(configured.CurrencyCode, currencyCode, StringComparison.OrdinalIgnoreCase)
            ? configured
            : CompanyBankingService.FindPreferredAccount(context.GetCompanyBankAccounts(borrowerId), currencyCode);

    /// <summary>A borrower is not put into default while its money merely sits in a deposit.</summary>
    private static async Task CoverInstalmentAsync(TickContext context, Loan loan, Guid borrowerId, decimal payment)
    {
        var currency = LoanCurrencyOf(context, loan);
        var account = SettlementAccountOf(context, loan, borrowerId, currency);
        await context.CoverChargeAsync(borrowerId, payment, currency, account);
    }

    /// <summary>
    /// A lender that closed its account in the loan's currency gets one back when an instalment is about to be paid: the
    /// money would otherwise reach no account.
    /// </summary>
    private static async Task EnsureLenderAccountAsync(
        TickContext context, Loan loan, Guid borrowerId, Guid lenderId, decimal payment)
    {
        var currency = LoanCurrencyOf(context, loan);
        if ((SettlementAccountOf(context, loan, borrowerId, currency)?.Balance ?? 0m) < payment
            || CompanyBankingService.FindPreferredAccount(context.GetCompanyBankAccounts(lenderId), currency) is not null)
        {
            return;
        }

        var opened = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(context.Db, lenderId, currency);
        context.BankAccountsById.TryAdd(opened.Id, opened);
    }

    private static int ComputePaymentsDue(Loan loan, long currentTick)
    {
        if (loan.TotalPayments <= 0) return 0;
        var ticksPerPayment = loan.DurationTicks / loan.TotalPayments;
        if (ticksPerPayment <= 0) return 1;

        var paymentsDue = 0;
        var checkTick = loan.NextPaymentTick;
        while (checkTick <= currentTick && loan.PaymentsMade + paymentsDue < loan.TotalPayments)
        {
            paymentsDue++;
            checkTick += ticksPerPayment;
        }

        return Math.Max(1, paymentsDue);
    }

    private static decimal ComputeTickInterest(Loan loan)
    {
        var periodicRate = (loan.AnnualInterestRatePercent / 100m) / GameConstants.TicksPerYear;
        return decimal.Round(loan.RemainingPrincipal * periodicRate, 4, MidpointRounding.AwayFromZero);
    }

    private static decimal ComputePrincipalForPayment(Loan loan, bool isLastPayment)
    {
        if (isLastPayment)
        {
            return decimal.Round(loan.RemainingPrincipal, 4, MidpointRounding.AwayFromZero);
        }

        var paymentsRemaining = Math.Max(1, loan.TotalPayments - loan.PaymentsMade);
        var principal = decimal.Round(loan.RemainingPrincipal / paymentsRemaining, 4, MidpointRounding.AwayFromZero);
        return Math.Min(principal, loan.RemainingPrincipal);
    }

    /// <summary>
    /// The part of a principal repayment that settles accrued missed-payment penalty: the penalty is part of the remaining
    /// principal, so each repayment settles the same proportion of both.
    /// </summary>
    internal static decimal ComputePenaltyShare(Loan loan, decimal principalPayment)
    {
        if (loan.AccumulatedPenalty <= 0m || loan.RemainingPrincipal <= 0m || principalPayment <= 0m)
        {
            return 0m;
        }

        var ratio = Math.Min(1m, principalPayment / loan.RemainingPrincipal);
        return decimal.Round(Math.Min(loan.AccumulatedPenalty, loan.AccumulatedPenalty * ratio), 4, MidpointRounding.AwayFromZero);
    }

    private static void ProcessSinglePayment(
        TickContext context,
        Loan loan,
        Company borrower,
        Company lender,
        decimal totalPayment,
        decimal principalPayment,
        decimal interestPayment,
        long paymentTick,
        bool isLastPayment)
    {
        var ticksPerPayment = loan.TotalPayments > 0 ? loan.DurationTicks / loan.TotalPayments : loan.DurationTicks;
        if (ticksPerPayment <= 0)
        {
            ticksPerPayment = 1;
        }

        var loanCurrencyCode = LoanCurrencyOf(context, loan);
        var borrowerSettlementAccount = SettlementAccountOf(context, loan, borrower.Id, loanCurrencyCode);
        var availableBorrowerBalance = borrowerSettlementAccount?.Balance ?? 0m;

        if (availableBorrowerBalance >= totalPayment)
        {
            // Successful payment.
            if (borrowerSettlementAccount is null)
            {
                return;
            }
            borrowerSettlementAccount.Balance -= totalPayment;

            CompanyBankingService.TryCredit(context.GetCompanyBankAccounts(lender.Id), totalPayment, loanCurrencyCode, out var lenderCreditedAccount);

            // The principal repaid includes a proportional share of any accrued missed-payment penalty. That share is settled now:
            // it becomes a real expense for the borrower and income for the lender, and the rest stays plain principal. The cash
            // moved (principalPayment) is unchanged.
            var penaltyShare = ComputePenaltyShare(loan, principalPayment);
            var pureprincipal = principalPayment - penaltyShare;
            loan.AccumulatedPenalty = Math.Max(0m, loan.AccumulatedPenalty - penaltyShare);
            loan.RemainingPrincipal = Math.Max(0m, loan.RemainingPrincipal - principalPayment);
            loan.PaymentsMade++;
            loan.PaymentAmount = totalPayment;
            loan.NextPaymentTick = paymentTick + ticksPerPayment;

            // If borrower was overdue, restore to active.
            if (loan.Status == LoanStatus.Overdue)
            {
                loan.Status = LoanStatus.Active;
                loan.MissedPayments = 0;
                loan.DefaultedAtTick = null;
            }
            loan.ConcurrencyToken = Guid.NewGuid();

            // Borrower ledger: principal repayment.
            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = borrower.Id,
                BankAccountId = borrowerSettlementAccount?.Id,
                Category = LedgerCategory.LoanRepaymentPrincipal,
                Description = $"Loan repayment (principal) – payment {loan.PaymentsMade}/{loan.TotalPayments}",
                Amount = -pureprincipal,
                RecordedAtTick = context.CurrentTick,
                RecordedAtUtc = DateTime.UtcNow
            });

            if (penaltyShare > 0m)
            {
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = borrower.Id,
                    BankAccountId = borrowerSettlementAccount?.Id,
                    Category = LedgerCategory.LoanPenalty,
                    Description = $"Missed-payment penalty paid with payment {loan.PaymentsMade}/{loan.TotalPayments}",
                    Amount = -penaltyShare,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow
                });
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = lender.Id,
                    BankAccountId = lenderCreditedAccount?.Id,
                    Category = LedgerCategory.LoanInterestIncome,
                    Description = $"Late-payment penalty income from {borrower.Name} – payment {loan.PaymentsMade}/{loan.TotalPayments}",
                    Amount = penaltyShare,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow
                });
            }

            // Lender ledger: principal income.
            if (pureprincipal > 0m)
            {
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = lender.Id,
                    BankAccountId = lenderCreditedAccount?.Id,
                    Category = LedgerCategory.LoanRepaymentPrincipal,
                    Description = $"Loan repayment (principal) from {borrower.Name} – payment {loan.PaymentsMade}/{loan.TotalPayments}",
                    Amount = pureprincipal,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow
                });
            }

            // Borrower ledger: interest expense.
            if (interestPayment > 0m)
            {
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = borrower.Id,
                    BankAccountId = borrowerSettlementAccount?.Id,
                    Category = LedgerCategory.LoanInterestExpense,
                    Description = $"Loan interest expense – payment {loan.PaymentsMade}/{loan.TotalPayments}",
                    Amount = -interestPayment,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow
                });
            }

            // Lender ledger: interest income.
            if (interestPayment > 0m)
            {
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = lender.Id,
                    BankAccountId = lenderCreditedAccount?.Id,
                    Category = LedgerCategory.LoanInterestIncome,
                    Description = $"Loan interest income from {borrower.Name} – payment {loan.PaymentsMade}/{loan.TotalPayments}",
                    Amount = interestPayment,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow
                });
            }

            // Check if fully repaid.
            if (isLastPayment || loan.PaymentsMade >= loan.TotalPayments || loan.RemainingPrincipal <= 0m)
            {
                loan.Status = LoanStatus.Repaid;
                loan.RemainingPrincipal = 0m;
                loan.ClosedAtUtc = DateTime.UtcNow;

                // Free the capacity on the offer.
                loan.LoanOffer.UsedCapacity = Math.Max(0m, loan.LoanOffer.UsedCapacity - loan.OriginalPrincipal);
            }
        }
        else
        {
            // Missed payment.
            loan.MissedPayments++;
            loan.NextPaymentTick = paymentTick + ticksPerPayment;

            // Apply penalty on remaining principal.
            var penalty = decimal.Round(loan.RemainingPrincipal * MissedPaymentPenaltyRate, 4, MidpointRounding.AwayFromZero);
            loan.AccumulatedPenalty += penalty;
            loan.RemainingPrincipal += penalty;

            // Charge borrower whatever cash they have as partial payment (optional, simple model: skip full payment).
            // For first pass: record missed payment only (no partial payment collection).

            // The penalty is added to the loan balance (a debt); no cash leaves the borrower now and it is paid later as part of
            // the repayment. The ledger is a record of cash movements that reconciles with bank balances, so the accrual is
            // shown as an informational zero-amount row instead of a phantom debit (found by the economy invariant suite).
            if (penalty > 0m)
            {
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = borrower.Id,
                    BankAccountId = borrowerSettlementAccount?.Id,
                    Category = LedgerCategory.LoanPenalty,
                    Description = $"Missed loan payment #{loan.MissedPayments}: penalty of {penalty.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)} added to the loan balance",
                    Amount = 0m,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow
                });
            }

            // Update status.
            var previousStatus = loan.Status;
            loan.Status = loan.MissedPayments >= DefaultedMissedPaymentThreshold
                ? LoanStatus.Defaulted
                : LoanStatus.Overdue;

            if (!loan.DefaultedAtTick.HasValue)
            {
                loan.DefaultedAtTick = context.CurrentTick;
            }

            // Auto-list collateral building for sale at (1 − ForeclosureAutoListDiscount) of appraised value.
            if (loan.CollateralBuildingId.HasValue && loan.CollateralAppraisedValue.HasValue)
            {
                var collateralBuilding = context.Db.Buildings
                    .FirstOrDefault(b => b.Id == loan.CollateralBuildingId.Value && !b.IsForSale && b.DestroyedAtUtc == null);
                if (collateralBuilding is not null)
                {
                    var buildingCurrencyCode = context.CitiesById.TryGetValue(collateralBuilding.CityId, out var buildingCity)
                        ? buildingCity.CurrencyCode
                        : "EUR";
                    var foreclosureLoanCurrencyCode = context.BuildingsById.TryGetValue(loan.BankBuildingId, out var foreclosureLoanBankBuilding)
                        && context.CitiesById.TryGetValue(foreclosureLoanBankBuilding.CityId, out var bankCity)
                        ? bankCity.CurrencyCode
                        : buildingCurrencyCode;

                    var collateralAppraisedInBuildingCurrency = decimal.Round(
                        FxRateHelper.ConvertAmount(
                            loan.CollateralAppraisedValue.Value,
                            foreclosureLoanCurrencyCode,
                            buildingCurrencyCode,
                            context.EurFxRates),
                        2,
                        MidpointRounding.AwayFromZero);

                    collateralBuilding.IsForSale = true;
                    collateralBuilding.AskingPrice = decimal.Round(
                        collateralAppraisedInBuildingCurrency * (1m - GameConstants.ForeclosureAutoListDiscount),
                        2,
                        MidpointRounding.AwayFromZero);
                    collateralBuilding.ListedAtUtc = DateTime.UtcNow;
                    collateralBuilding.ConcurrencyToken = Guid.NewGuid();
                }
            }

            if (loan.Status == LoanStatus.Defaulted)
            {
                // Capacity remains locked (lender is owed money but capacity was consumed).
                loan.ClosedAtUtc = DateTime.UtcNow;
            }
            loan.ConcurrencyToken = Guid.NewGuid();

            var overdueAmount = decimal.Round(principalPayment + interestPayment + penalty, 2, MidpointRounding.AwayFromZero);
            var bankBuildingName = context.BuildingsById.TryGetValue(loan.BankBuildingId, out var bankBuilding)
                ? bankBuilding.Name
                : "Bank";
            var collateralBuildingName = loan.CollateralBuildingId.HasValue
                && context.BuildingsById.TryGetValue(loan.CollateralBuildingId.Value, out var collateral)
                ? collateral.Name
                : "Collateral building";
            var ticksRemaining = Math.Max(0L, (loan.DefaultedAtTick ?? context.CurrentTick) + ForeclosureWindowTicks - context.CurrentTick);

            PlayerNotificationService.Add(
                context.Db,
                borrower.PlayerId,
                PlayerNotificationType.LoanPaymentMissed,
                new NotificationText(
                    "loanPaymentMissed",
                    "Loan payment missed",
                    $"You have a missed payment at {bankBuildingName}. {overdueAmount:0.##} {LoanCurrencyOf(context, loan)} overdue. Building {collateralBuildingName} will be seized in {ticksRemaining} ticks if unresolved.",
                    new { bank = bankBuildingName, amount = NotificationArgs.Money(overdueAmount), currency = LoanCurrencyOf(context, loan), building = collateralBuildingName, ticks = ticksRemaining }),
                context.CurrentTick,
                borrower.Id,
                loan.CollateralBuildingId,
                loanId: loan.Id,
                bankAccountId: loan.BorrowerBankAccountId,
                severity: PlayerNotificationSeverity.Warning,
                relatedEntityType: "LOAN",
                relatedEntityId: loan.Id);

            if (loan.Status == LoanStatus.Defaulted
                && previousStatus != LoanStatus.Defaulted
                && !context.HasUnreadNotification(
                    borrower.PlayerId,
                    PlayerNotificationType.LoanDefault,
                    relatedEntityId: loan.Id,
                    companyId: borrower.Id,
                    buildingId: loan.CollateralBuildingId,
                    loanId: loan.Id))
            {
                PlayerNotificationService.Add(
                    context.Db,
                    borrower.PlayerId,
                    PlayerNotificationType.LoanDefault,
                    new NotificationText(
                        "loanDefault",
                        "Loan default",
                        $"{borrower.Name} defaulted on the loan at {bankBuildingName}. Collateral at {collateralBuildingName} is now in foreclosure.",
                        new { company = borrower.Name, bank = bankBuildingName, building = collateralBuildingName }),
                    context.CurrentTick,
                    borrower.Id,
                    loan.CollateralBuildingId,
                    loanId: loan.Id,
                    bankAccountId: loan.BorrowerBankAccountId,
                    severity: PlayerNotificationSeverity.Critical,
                    relatedEntityType: "LOAN",
                    relatedEntityId: loan.Id);
            }
        }
    }
}
