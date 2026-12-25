using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>Stock taken out by a player leaves no movement history, so the emptied unit's idle time has to restart.</summary>
public static class UnitIdleClock
{
    /// <summary>
    /// Restarts the idle clock of those units that the pending, unsaved removals leave with less than one unit of stock.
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
            if (stock.Where(i => i.BuildingUnitId == unit.Id).Sum(i => i.Quantity) < 1m)
            {
                unit.ConfiguredAtTick = currentTick;
            }
        }
    }
}
