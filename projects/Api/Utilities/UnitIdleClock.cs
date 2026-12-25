using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>Stock taken out by a player leaves no movement history, so the emptied unit's idle time has to restart.</summary>
public static class UnitIdleClock
{
    /// <summary>
    /// Restarts the idle clock of those units that the pending, unsaved removals take from at least one unit of stock to less.
    /// A shelf that was already sold out stays so, whatever happens to its remainder.
    /// </summary>
    public static async Task RestartIfEmptiedAsync(
        AppDbContext db, IEnumerable<Guid?> unitIds, long currentTick, CancellationToken cancellationToken = default)
    {
        var ids = unitIds.OfType<Guid>().Distinct().ToList();
        // Tracked queries return the instances the caller has already changed, with their new quantities.
        var stock = await db.Inventories
            .Where(i => i.BuildingUnitId != null && ids.Contains(i.BuildingUnitId.Value))
            .ToListAsync(cancellationToken);
        var units = await db.BuildingUnits.Where(u => ids.Contains(u.Id)).ToListAsync(cancellationToken);

        foreach (var unit in units)
        {
            var held = stock.Where(i => i.BuildingUnitId == unit.Id).ToList();
            if (held.Sum(i => i.Quantity) < 1m && held.Sum(i => db.Entry(i).Property(x => x.Quantity).OriginalValue) >= 1m)
            {
                unit.ConfiguredAtTick = currentTick;
            }
        }
    }
}
