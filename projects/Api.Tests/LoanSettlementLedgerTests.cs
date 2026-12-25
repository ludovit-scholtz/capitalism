using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

public sealed class LoanSettlementLedgerTests
{
    [Theory]
    [InlineData(-1_000, 100, -900, -100, LedgerCategory.LoanPenalty)]
    [InlineData(1_000, 100, 900, 100, LedgerCategory.LoanInterestIncome)]
    [InlineData(-500, 2_000, 0, -500, LedgerCategory.LoanPenalty)]
    public async Task PenaltyInsideARepayment_IsBookedAsProfitOrLoss(
        int amount, int accumulatedPenalty, int principal, int penalty, string penaltyCategory)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var repayment = new LedgerEntry
        {
            Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), Category = LedgerCategory.LoanRepaymentPrincipal,
            Description = "Settlement", Amount = amount,
        };

        LoanSettlementLedger.Add(db.LedgerEntries, repayment, accumulatedPenalty, Math.Abs(amount));

        var rows = db.LedgerEntries.Local.ToList();
        Assert.Equal(principal, rows.Where(row => row.Category == LedgerCategory.LoanRepaymentPrincipal).Sum(row => row.Amount));
        Assert.DoesNotContain(rows, row => row.Amount == 0m);
        // What the borrower paid as penalty still shows in its cash flow.
        Assert.Equal(amount < 0 ? -penalty : 0m, LedgerCalculator.GetTotalLoanPenalties(rows));
        Assert.Equal(penalty, rows.Single(row => row.Category == penaltyCategory).Amount);
    }
}
