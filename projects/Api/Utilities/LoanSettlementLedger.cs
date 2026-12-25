using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// Statement rows for a loan settled out of a forced sale or foreclosure. Late-payment penalties sit inside the
/// remaining principal, but unlike principal they are the borrower's expense and the lender's income.
/// </summary>
public static class LoanSettlementLedger
{
    public static void Add(DbSet<LedgerEntry> ledger, LedgerEntry repayment, decimal accumulatedPenalty, decimal paid)
    {
        var penalty = paid <= 0m
            ? 0m
            : decimal.Round(
                repayment.Amount * Math.Clamp(accumulatedPenalty, 0m, paid) / paid, 4, MidpointRounding.AwayFromZero);
        repayment.Amount -= penalty;
        if (repayment.Amount != 0m)
        {
            ledger.Add(repayment);
        }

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
