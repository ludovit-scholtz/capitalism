using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbContext
{
    /// <summary>
    /// Dates every new building unit with the current game tick, wherever it was created, so that a unit that has never
    /// moved anything can be told apart from one that has been idle for days.
    /// </summary>
    private async Task StampNewBuildingUnitsAsync(CancellationToken cancellationToken)
    {
        var added = ChangeTracker.Entries<BuildingUnit>()
            .Where(entry => entry.State == EntityState.Added && entry.Entity.ConfiguredAtTick == 0L)
            .Select(entry => entry.Entity)
            .ToList();
        if (added.Count == 0)
        {
            return;
        }

        var currentTick = GameStates.Local.Select(state => (long?)state.CurrentTick).FirstOrDefault()
            ?? await GameStates.AsNoTracking().Select(state => state.CurrentTick).FirstOrDefaultDeterministicAsync(cancellationToken);
        foreach (var unit in added)
        {
            unit.ConfiguredAtTick = currentTick;
        }
    }
}
