using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Query
{
    /// <summary>Tax figures of one year's ledger rows, converted as the charge is and shown in one currency.</summary>
    private static async Task<(decimal Paid, decimal TaxableIncome, decimal Estimate)> ComputeLedgerTaxAsync(
        AppDbContext db,
        IReadOnlyCollection<LedgerEntry> entries,
        decimal taxRate,
        string currencyCode,
        IReadOnlyDictionary<string, decimal> rates)
    {
        var inUsd = await CompanyMoney.InUsdAsync(db, entries, rates);
        var taxableIncomeUsd = LedgerCalculator.ComputeTaxableIncome(inUsd);
        return (
            CompanyMoney.FromUsd(LedgerCalculator.GetTotalTaxPaid(inUsd), currencyCode, rates),
            CompanyMoney.FromUsd(taxableIncomeUsd, currencyCode, rates),
            CompanyMoney.FromUsd(GameTime.ComputeEstimatedIncomeTax(taxableIncomeUsd, taxRate), currencyCode, rates));
    }

    /// <summary>
    /// Tax is filed per account in its currency, so the history rows convert it; the running year also shows the taxable
    /// income and estimate the charge will use. Only tax rows and the running year are loaded.
    /// </summary>
    private static async Task ConvertHistoryTaxAsync(
        AppDbContext db,
        Guid companyId,
        Dictionary<int, CompanyLedgerHistoryYear> history,
        int currentGameYear,
        decimal taxRate,
        string currencyCode,
        IReadOnlyDictionary<string, decimal> rates)
    {
        var yearStart = GameTime.GetStartTickForGameYear(currentGameYear);
        var entries = await db.LedgerEntries
            .AsNoTracking()
            .Where(entry => entry.CompanyId == companyId
                && (entry.Category == LedgerCategory.Tax || entry.RecordedAtTick >= yearStart))
            .ToListAsync();
        var byYear = entries.ToLookup(entry => GameTime.GetGameYear(Math.Max(0L, entry.RecordedAtTick)));

        foreach (var (year, row) in history)
        {
            var tax = await ComputeLedgerTaxAsync(db, byYear[year].ToList(), taxRate, currencyCode, rates);
            row.NetIncome += row.TotalTaxPaid - tax.Paid;
            row.TotalTaxPaid = tax.Paid;
            if (year == currentGameYear)
            {
                row.TaxableIncome = tax.TaxableIncome;
                row.EstimatedIncomeTax = tax.Estimate;
            }
            else
            {
                row.EstimatedIncomeTax = tax.Paid;
            }
        }
    }
}
