using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine;

/// <summary>
/// The tick holds its accounts for as long as it runs, so a player can move money in the meantime. Instead of
/// overwriting that, or losing the whole tick, the tick's change to each balance is added to what is stored now.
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
                when (attempt < MaxAttempts && ex.Entries.Any(entry => entry.Entity is BankAccount))
            {
                // An account deleted meanwhile cannot be merged, so trying again is pointless.
                if (!await TryRebaseAsync(db, cancellationToken))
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
            var merged = row.Balance + (balance.CurrentValue - balance.OriginalValue);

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
                }
            }

            balance.CurrentValue = merged;
        }

        return true;
    }
}
