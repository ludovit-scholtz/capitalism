using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>
    /// Buy orders resting from before reserves had statement rows set their cash aside with none, so what comes back would
    /// show as money from nowhere. Runs while there is no reserve row at all: from then on every order writes its own.
    /// </summary>
    internal static async Task AddMissingOrderReserveRowsAsync(AppDbContext db)
    {
        if (await db.LedgerEntries.AnyAsync(row => row.Category == LedgerCategory.StockOrderReserve))
        {
            return;
        }

        var orders = await db.LimitOrders.AsNoTracking()
            .Where(order => order.OwnerCompanyId != null && order.ReservedCashRemaining > 0m
                && (order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled))
            .ToListAsync();
        foreach (var order in orders)
        {
            StockLimitOrderMatchingService.RecordReserve(db, order, -order.ReservedCashRemaining, order.CreatedAtTick);
        }

        await db.SaveChangesAsync();
    }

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
