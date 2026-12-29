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
    /// the deposit was withdrawn. The depositor keeps the money; the bank gets back, once per deposit, what is still on an
    /// open one.
    /// </summary>
    internal static async Task RefundDoublePaidInterestAsync(AppDbContext db)
    {
        // Only interest added to a deposit was filed on the deposit itself.
        var rows = await db.LedgerEntries.AsNoTracking()
            .Where(row => row.Category == LedgerCategory.DepositInterestReceived && row.BankAccountId != null)
            .Join(
                db.BankAccounts.Where(account => account.DepositedAtTick != null && account.BankBuildingId != null && account.ClosedAtUtc == null),
                // Paid by this deposit's own bank: older rows were filed on any funding account, even a deposit elsewhere.
                row => new { Account = row.BankAccountId, Bank = row.BuildingId },
                account => new { Account = (Guid?)account.Id, Bank = account.BankBuildingId },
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
            // Charges could once spend a deposit directly, so only what is still on it will be paid a second time.
            var amount = decimal.Round(Math.Min(interest.Amount, deposit.Balance), 2, MidpointRounding.ToZero);
            if (bank.IsGovernmentOwned || amount <= 0m
                || await db.LedgerEntries.AnyAsync(row => row.BuildingId == bank.Id && row.Description == description))
            {
                continue;
            }

            var cash = await CompanyBankingService.EnsurePreferredAccountAsync(db, bank.CompanyId, deposit.CurrencyCode);
            cash.Balance += amount;
            cash.ConcurrencyToken = Guid.NewGuid();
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
    /// Sets every bank's deposit total to its customers' open accounts plus its capital. Totals written before the
    /// double-counting fixes drifted from that. The capital share already counted is kept while it is plausible: at least
    /// what the capital account still holds and at most the city's requirement, because a bank may have paid withdrawals
    /// out of its capital without that leaving the total.
    /// </summary>
    internal static async Task RecountBankDepositTotalsAsync(AppDbContext db)
    {
        var banks = await db.Buildings.Where(building => building.Type == BuildingType.Bank).ToListAsync();
        var accounts = await db.BankAccounts.AsNoTracking()
            .Where(account => account.BankBuildingId != null
                && (account.IsBaseCapitalDeposit || (account.DepositedAtTick != null && account.ClosedAtUtc == null)))
            .ToListAsync();
        var byBank = accounts.ToLookup(account => account.BankBuildingId!.Value);
        foreach (var bank in banks)
        {
            var customers = byBank[bank.Id].Where(account => !account.IsBaseCapitalDeposit).Sum(account => account.Balance);
            var capital = byBank[bank.Id].FirstOrDefault(account => account.IsBaseCapitalDeposit);
            var share = 0m;
            if (capital is not null)
            {
                var required = Mutation.GetBaseCapitalRequirement(capital.CurrencyCode);
                var held = capital.ClosedAtUtc is null ? Math.Clamp(capital.Balance, 0m, required) : 0m;
                share = Math.Clamp(bank.TotalDeposits - customers, held, required);
            }

            bank.TotalDeposits = customers + share;
        }

        await db.SaveChangesAsync();
    }
}
