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
}
