using Api.Data.Entities;
using Api.Types;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    private const string DoubleInterestRefund = "Deposit interest charged twice returned";

    /// <summary>
    /// Until #755 deposit interest left the bank's cash and was also added to the deposit, so the bank paid it again when
    /// the deposit was withdrawn. The depositor keeps the money and the bank gets the second charge back, once per deposit.
    /// </summary>
    internal static async Task RefundDoublePaidInterestAsync(AppDbContext db)
    {
        // Only interest added to a deposit was filed on the deposit itself.
        var rows = await db.LedgerEntries.AsNoTracking()
            .Where(row => row.Category == LedgerCategory.DepositInterestReceived && row.BankAccountId != null)
            .Join(
                db.BankAccounts.Where(account => account.DepositedAtTick != null && account.BankBuildingId != null),
                row => row.BankAccountId,
                account => account.Id,
                (row, account) => new { row.Amount, account.Id })
            .GroupBy(row => row.Id)
            .Select(group => new { DepositId = group.Key, Amount = group.Sum(row => row.Amount) })
            .ToListAsync();
        if (rows.Count == 0)
        {
            return;
        }

        var tick = await db.GameStates.AsNoTracking().Select(state => state.CurrentTick).FirstOrDefaultDeterministicAsync();
        foreach (var interest in rows)
        {
            var deposit = await db.BankAccounts.Include(account => account.BankBuilding).SingleAsync(account => account.Id == interest.DepositId);
            var bank = deposit.BankBuilding!;
            var description = $"{DoubleInterestRefund} ({deposit.AccountNumber})";
            var amount = decimal.Round(interest.Amount, 2, MidpointRounding.ToZero);
            if (bank.IsGovernmentOwned || amount <= 0m
                || await db.LedgerEntries.AnyAsync(row => row.BuildingId == bank.Id && row.Description == description))
            {
                continue;
            }

            var cash = await CompanyBankingService.EnsurePreferredAccountAsync(db, bank.CompanyId, deposit.CurrencyCode);
            cash.Balance += amount;
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = bank.CompanyId,
                BuildingId = bank.Id,
                BankAccountId = cash.Id,
                Category = LedgerCategory.BankAccountTransferIn,
                Description = description,
                Amount = amount,
                RecordedAtTick = tick,
                RecordedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }
    }

    /// <summary>
    /// Sets every bank's deposit total to what its open accounts hold for it: customers' money, and base capital up to the
    /// city's requirement. Totals written before the double-counting fixes drifted from that.
    /// </summary>
    internal static async Task RecountBankDepositTotalsAsync(AppDbContext db)
    {
        var banks = await db.Buildings.Where(building => building.Type == BuildingType.Bank).ToListAsync();
        var accounts = await db.BankAccounts.AsNoTracking()
            .Where(account => account.BankBuildingId != null && account.ClosedAtUtc == null
                && (account.DepositedAtTick != null || account.IsBaseCapitalDeposit))
            .Select(account => new { BankId = account.BankBuildingId!.Value, account.Balance, account.IsBaseCapitalDeposit, account.CurrencyCode })
            .ToListAsync();
        var totals = accounts.GroupBy(account => account.BankId).ToDictionary(
            group => group.Key,
            group => group.Sum(account => account.IsBaseCapitalDeposit
                ? Math.Min(account.Balance, Mutation.GetBaseCapitalRequirement(account.CurrencyCode))
                : account.Balance));
        foreach (var bank in banks)
        {
            bank.TotalDeposits = totals.GetValueOrDefault(bank.Id);
        }

        await db.SaveChangesAsync();
    }
}
