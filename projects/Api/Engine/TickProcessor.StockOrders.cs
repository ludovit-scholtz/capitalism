using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine;

public sealed partial class TickProcessor
{
    /// <summary>
    /// Fills stock orders that cross, after the tick itself has been saved: players place and cancel orders while a tick
    /// runs, and a conflict over an order must not throw the whole tick away. A failure here is retried next tick.
    /// </summary>
    private async Task MatchStockOrdersAsync(long currentTick, CancellationToken ct)
    {
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(ct);
        var companyIds = await db.LimitOrders.AsNoTracking()
            .Where(order => order.Status == LimitOrderStatus.Open || order.Status == LimitOrderStatus.PartiallyFilled)
            .Select(order => order.CompanyId)
            .Distinct()
            .ToListAsync(ct);
        foreach (var companyId in companyIds)
        {
            try
            {
                // Matching must see the rows as they are now, not as the tick loaded them.
                db.ChangeTracker.Clear();
                await StockLimitOrderMatchingService.MatchForCompanyAsync(db, companyId, currentTick, ct);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One company's failure must not stop the others; its open orders wait for the next tick.
                db.ChangeTracker.Clear();
                logger.LogWarning(ex, "Tick {Tick} – stock order matching failed for company {CompanyId}.", currentTick, companyId);
            }
        }
    }
}
