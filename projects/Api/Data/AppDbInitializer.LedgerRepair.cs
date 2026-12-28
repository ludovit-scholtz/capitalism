using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>
    /// Until #627 a missed loan payment wrote its penalty as money paid out, though none moved. The penalty is booked when
    /// it is paid, so those old rows would count it twice as a cost and a tax deduction. Runs on every start and finds
    /// nothing the second time.
    /// </summary>
    internal static async Task ZeroAccruedPenaltyRowsAsync(AppDbContext db)
    {
        var rows = await db.LedgerEntries
            .Where(row => row.Category == LedgerCategory.LoanPenalty && row.Amount != 0m
                && row.Description.StartsWith("Missed loan payment penalty"))
            .ToListAsync();
        if (rows.Count == 0)
        {
            return;
        }

        foreach (var row in rows)
        {
            row.Amount = 0m;
        }

        await db.SaveChangesAsync();
    }
}
