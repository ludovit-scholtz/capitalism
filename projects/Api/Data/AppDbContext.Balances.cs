using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbContext
{
    /// <summary>
    /// Gives every account whose balance is about to be written a new concurrency token, so that a second
    /// write based on the old balance fails instead of silently replacing the first one. Done here so that
    /// no money action can forget it.
    /// </summary>
    private void RotateBalanceTokens()
    {
        foreach (var entry in ChangeTracker.Entries<BankAccount>())
        {
            if (entry.State != EntityState.Modified || !entry.Property(account => account.Balance).IsModified)
            {
                continue;
            }

            var token = entry.Property(account => account.ConcurrencyToken);
            if (token.CurrentValue == token.OriginalValue)
            {
                token.CurrentValue = Guid.NewGuid();
            }
        }
    }
}
