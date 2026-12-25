using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine;

public sealed partial class TickContext
{
    /// <summary>
    /// Restarts the idle clock of every unit in a building that is not running this tick (suspended, on strike, without power
    /// or staff), so that the time it was stopped is not later read as idleness. Only that column is written, so a change the
    /// player makes to the unit while the tick runs is not overwritten. Call after the other unit changes were marked.
    /// </summary>
    public void RestartIdleClockOfStoppedUnits(AppDbContext db)
    {
        var tracked = db.ChangeTracker.TrackedEntriesWithoutDetection<BuildingUnit>().ToDictionary(entry => entry.Entity.Id);
        foreach (var building in BuildingsById.Values)
        {
            if (!(building.IsSuspendedForFunds || GetOperationalEfficiency(building) <= 0m)
                || !UnitsByBuilding.TryGetValue(building.Id, out var units))
            {
                continue;
            }

            foreach (var unit in units)
            {
                unit.ConfiguredAtTick = CurrentTick;
                if (!tracked.TryGetValue(unit.Id, out var entry))
                {
                    entry = db.Entry(unit);
                    entry.State = EntityState.Unchanged;
                }
                else if (entry.State is EntityState.Deleted or EntityState.Added)
                {
                    continue;
                }

                entry.Property(u => u.ConfiguredAtTick).CurrentValue = CurrentTick;
                entry.Property(u => u.ConfiguredAtTick).IsModified = true;
            }
        }
    }
}
