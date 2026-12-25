using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// Statement rows for a loan settled out of a forced sale or foreclosure. Late-payment penalties sit inside the
/// remaining principal, but unlike principal they are the borrower's expense and the lender's income.
/// </summary>
public static class LoanSettlementLedger
{
    /// <summary>
    /// A borrower that is paid only the surplus of a foreclosure never sees the debt leave its account, so the
    /// penalty it settled is booked as an expense against an equal reduction of the debt, moving no cash.
    /// </summary>
    public static void AddForeclosedBorrowerPenalty(
        DbSet<LedgerEntry> ledger, Guid companyId, Guid loanCurrencyAccountId, Guid buildingId,
        decimal accumulatedPenalty, decimal paid, long tick)
    {
        var penalty = Math.Clamp(accumulatedPenalty, 0m, Math.Max(0m, paid));
        if (penalty == 0m)
        {
            return;
        }

        foreach (var (category, amount) in new[]
                 {
                     (LedgerCategory.LoanPenalty, -penalty), (LedgerCategory.LoanRepaymentPrincipal, penalty),
                 })
        {
            ledger.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = companyId,
                // Named explicitly: an unfiled row could be attached to an account in another currency on save.
                BankAccountId = loanCurrencyAccountId,
                BuildingId = buildingId,
                Category = category,
                Description = "Missed-payment penalty settled by foreclosure",
                Amount = amount,
                RecordedAtTick = tick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }

    public static void Add(DbSet<LedgerEntry> ledger, LedgerEntry repayment, decimal accumulatedPenalty, decimal paid)
    {
        var penalty = paid <= 0m
            ? 0m
            : decimal.Round(
                repayment.Amount * Math.Clamp(accumulatedPenalty, 0m, paid) / paid, 4, MidpointRounding.AwayFromZero);
        repayment.Amount -= penalty;
        ledger.Add(repayment);
        if (penalty == 0m)
        {
            return;
        }

        ledger.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            CompanyId = repayment.CompanyId,
            // The borrower's expense belongs to the collateral building; the lender does not own it.
            BuildingId = penalty < 0m ? repayment.BuildingId : null,
            BankAccountId = repayment.BankAccountId,
            Category = penalty < 0m ? LedgerCategory.LoanPenalty : LedgerCategory.LoanInterestIncome,
            Description = $"Missed-payment penalty settled: {repayment.Description}",
            Amount = penalty,
            RecordedAtTick = repayment.RecordedAtTick,
            RecordedAtUtc = repayment.RecordedAtUtc,
        });
    }
}
