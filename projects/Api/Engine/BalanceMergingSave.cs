using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Api.Engine;

/// <summary>
/// The tick holds its accounts for as long as it runs, so a player can move money in the meantime. Instead of
/// overwriting that, or losing the whole tick, the tick's change to each balance is added to what is stored now.
/// The same goes for a bank's deposit total and central bank debt, when its building changed meanwhile but not its owner.
/// </summary>
public static class BalanceMergingSave
{
    private const int MaxAttempts = 10;

    public static async Task SaveAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateConcurrencyException ex)
                when (attempt < MaxAttempts && ex.Entries.Any(entry => entry.Entity is BankAccount or Building))
            {
                // An account deleted or closed meanwhile cannot take the change: fail the tick rather than strand money.
                if (ex.Entries.Any(entry => entry.Entity is Building && !ChangedOnlyBankTotals(entry))
                    || !await TryRebaseAsync(db, cancellationToken)
                    || !await TryRebaseBanksAsync(db, cancellationToken))
                {
                    throw;
                }
            }
        }
    }

    private static async Task<bool> TryRebaseAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var entries = db.ChangeTracker.Entries<BankAccount>()
            .Where(entry => entry.State == EntityState.Modified)
            .ToList();
        var ids = entries.Select(entry => entry.Entity.Id).ToList();
        var stored = await db.BankAccounts.AsNoTracking()
            .Where(account => ids.Contains(account.Id))
            .ToDictionaryAsync(account => account.Id, cancellationToken);

        foreach (var entry in entries)
        {
            if (!stored.TryGetValue(entry.Entity.Id, out var row))
            {
                return false;
            }

            var balance = entry.Property(account => account.Balance);
            var change = balance.CurrentValue - balance.OriginalValue;
            var closedMeanwhile = row.ClosedAtUtc.HasValue && entry.Property(account => account.ClosedAtUtc).OriginalValue is null;
            if (closedMeanwhile && change != 0m)
            {
                return false;
            }

            var merged = row.Balance + change;
            // A withdrawal the depositor made meanwhile must not be paid out a second time by the tick.
            if (row.IsCustomerDeposit && change < 0m
                && (merged < 0m || (merged != 0m && entry.Property(account => account.ClosedAtUtc).CurrentValue.HasValue)))
            {
                return false;
            }

            TakeStored(entry, row);
            balance.CurrentValue = merged;
        }

        return true;
    }

    private static bool ChangedOnlyBankTotals(EntityEntry entry)
        => entry.State == EntityState.Modified
            && entry.Properties.All(property => !property.IsModified
                || property.Metadata.Name is nameof(Building.TotalDeposits) or nameof(Building.CentralBankDebt));

    private static async Task<bool> TryRebaseBanksAsync(AppDbContext db, CancellationToken cancellationToken)
    {
        var entries = db.ChangeTracker.Entries<Building>().Where(ChangedOnlyBankTotals).ToList();
        var ids = entries.Select(entry => entry.Entity.Id).ToList();
        var stored = await db.Buildings.AsNoTracking()
            .Where(building => ids.Contains(building.Id))
            .ToDictionaryAsync(building => building.Id, cancellationToken);

        foreach (var entry in entries)
        {
            // The tick charged or repaid the old owner's accounts, so a bank that changed hands cannot take its result.
            if (!stored.TryGetValue(entry.Entity.Id, out var row)
                || row.CompanyId != entry.Property(building => building.CompanyId).OriginalValue)
            {
                return false;
            }

            var deposits = entry.Property(building => building.TotalDeposits);
            var debt = entry.Property(building => building.CentralBankDebt);
            var mergedDeposits = row.TotalDeposits + (deposits.CurrentValue - deposits.OriginalValue);
            var mergedDebt = row.CentralBankDebt + (debt.CurrentValue - debt.OriginalValue);
            TakeStored(entry, row);
            (deposits.CurrentValue, debt.CurrentValue) = (mergedDeposits, mergedDebt);
        }

        return true;
    }

    /// <summary>Takes what is stored now as the starting point, keeping only the properties the tick itself changed.</summary>
    private static void TakeStored(EntityEntry entry, object row)
    {
        foreach (var property in entry.Properties)
        {
            if (property.Metadata.IsPrimaryKey())
            {
                continue;
            }

            var storedValue = property.Metadata.PropertyInfo!.GetValue(row);
            var changedByTick = property.IsModified;
            property.OriginalValue = storedValue;
            if (!changedByTick)
            {
                property.CurrentValue = storedValue;
                // Not the tick's change: a further conflict must copy it again, not keep this value.
                property.IsModified = false;
            }
        }
    }
}
