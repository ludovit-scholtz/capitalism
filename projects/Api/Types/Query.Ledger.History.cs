using Api.Data.Entities;
using Api.Engine;
using Api.Utilities;

namespace Api.Types;

public sealed partial class Query
{
    /// <summary>One database-side group: a game year (0-based index), category and sign of a company's ledger rows.</summary>
    internal sealed record LedgerYearAggregateRow(
        long YearIndex, string Category, string? CurrencyCode, decimal Total, long FirstTick, long LastTick);

    /// <summary>
    /// Groups a company's ledger rows per game year / category / currency / sign (positive vs non-positive amounts) in
    /// the database. Kept as one named query so a test can prove it translates for PostgreSQL (the unit tests run on
    /// the InMemory provider, which would not notice an untranslatable expression).
    /// </summary>
    internal static IQueryable<LedgerYearAggregateRow> HistoryAggregateQuery(IQueryable<LedgerEntry> ledgerEntries, Guid companyId) =>
        ledgerEntries
            .Where(e => e.CompanyId == companyId)
            .GroupBy(e => new
            {
                YearIndex = (e.RecordedAtTick < 0L ? 0L : e.RecordedAtTick) / GameConstants.TicksPerYear,
                e.Category,
                CurrencyCode = e.BankAccount != null ? e.BankAccount.CurrencyCode
                    : e.Building != null ? e.Building.City.CurrencyCode : null,
                IsPositive = e.Amount > 0m,
            })
            .Select(group => new LedgerYearAggregateRow(
                group.Key.YearIndex,
                group.Key.Category,
                group.Key.CurrencyCode,
                group.Sum(e => e.Amount),
                group.Min(e => e.RecordedAtTick),
                group.Max(e => e.RecordedAtTick)));

    /// <summary>
    /// Builds a ledger history year summary from database-side aggregates, so a company's whole ledger
    /// never has to be loaded into memory. A "positive" aggregate has Total &gt; 0 and a "negative" one
    /// Total &lt; 0, which matches the previous row-by-row Amount &gt; 0 / &lt; 0 filters.
    /// </summary>
    private static CompanyLedgerHistoryYear BuildCompanyLedgerHistoryYear(
        int gameYear,
        int currentGameYear,
        decimal taxRate,
        IReadOnlyCollection<LedgerYearAggregateRow> aggregates)
    {
        // The aggregates are split by sign, so they stand for the rows in every sum the yearly statement makes.
        var rows = aggregates.Select(e => new LedgerEntry { Category = e.Category, Amount = e.Total }).ToList();
        var taxableIncome = LedgerCalculator.ComputeTaxableIncome(rows);
        var totalTaxPaid = LedgerCalculator.GetTotalTaxPaid(rows);
        var estimatedIncomeTax = gameYear == currentGameYear
            ? GameTime.ComputeEstimatedIncomeTax(taxableIncome, taxRate)
            : totalTaxPaid;

        return new CompanyLedgerHistoryYear
        {
            GameYear = gameYear,
            IsCurrentGameYear = gameYear == currentGameYear,
            TotalRevenue = LedgerCalculator.GetTotalRevenue(rows),
            TotalLaborCosts = LedgerCalculator.GetTotalLaborCosts(rows),
            TotalEnergyCosts = LedgerCalculator.GetTotalEnergyCosts(rows),
            NetIncome = LedgerCalculator.ComputeNetIncome(rows),
            TotalTaxPaid = totalTaxPaid,
            TaxableIncome = taxableIncome,
            EstimatedIncomeTax = estimatedIncomeTax,
            FirstRecordedTick = aggregates.Count > 0 ? aggregates.Min(e => e.FirstTick) : 0,
            LastRecordedTick = aggregates.Count > 0 ? aggregates.Max(e => e.LastTick) : 0,
        };
    }

}
