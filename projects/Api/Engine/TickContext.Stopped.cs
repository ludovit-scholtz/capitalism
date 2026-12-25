using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Api.Engine;

public sealed partial class TickContext
{
    /// <summary>
    /// Notes when a building stops running (suspended, on strike, without power or staff) and, on the tick it runs again,
    /// restarts the idle clock of its units, so that the time it was stopped is not later read as idleness. Nothing is written
    /// while a building merely stays stopped, and only the clock column of a unit, so that a change the player makes to it
    /// while the tick runs is not overwritten. Call after the other unit changes were marked.
    /// </summary>
    public void TrackStoppedBuildings(AppDbContext db)
    {
        Dictionary<Guid, EntityEntry<BuildingUnit>>? tracked = null;
        foreach (var building in BuildingsById.Values)
        {
            if (building.IsSuspendedForFunds || GetOperationalEfficiency(building) <= 0m)
            {
                building.StoppedSinceTick ??= CurrentTick;
                continue;
            }

            if (building.StoppedSinceTick is null)
            {
                continue;
            }

            building.StoppedSinceTick = null;
            if (!UnitsByBuilding.TryGetValue(building.Id, out var units))
            {
                continue;
            }

            tracked ??= db.ChangeTracker.TrackedEntriesWithoutDetection<BuildingUnit>().ToDictionary(entry => entry.Entity.Id);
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
