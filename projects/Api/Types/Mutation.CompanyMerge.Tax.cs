using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>
    /// An absorbed company pays the tax on its income of the running game year; earlier years were settled when they ended.
    /// </summary>
    private static async Task SettleMergerTaxAsync(AppDbContext db, Company company, decimal taxRate, long currentTick)
    {
        var yearStart = GameTime.GetStartTickForGameYear(GameTime.GetGameYear(currentTick));
        var entries = await db.LedgerEntries.AsNoTracking()
            .Where(entry => entry.CompanyId == company.Id && entry.RecordedAtTick >= yearStart && entry.Category != LedgerCategory.Tax && entry.Category != LedgerCategory.MergerTax)
            .ToListAsync();
        var rates = await CompanyMoney.LoadRatesAsync(db);
        var taxDue = GameTime.ComputeEstimatedIncomeTax(
            LedgerCalculator.ComputeTaxableIncome(await CompanyMoney.InUsdAsync(db, entries, rates)), taxRate);
        if (taxDue <= 0m)
        {
            return;
        }

        // Paid from whatever the company has, so that a company short of cash cannot merge its way out of tax.
        var everyday = company.BankAccounts.Where(account => !account.IsBaseCapitalDeposit);
        await CompanyMoney.CoverFromDepositsAsync(
            db, company.Id, taxDue - CompanyMoney.BalanceUsd(everyday, rates), currentTick, rates);
        foreach (var (account, amount) in CompanyMoney.DebitUsd(company.BankAccounts, taxDue, rates))
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                BankAccountId = account.Id,
                Category = LedgerCategory.MergerTax,
                Description = "Merger settlement tax",
                Amount = -amount,
                RecordedAtTick = currentTick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }
}
