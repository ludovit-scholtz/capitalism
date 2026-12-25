namespace Api.Engine;

public sealed partial class TickContext
{
    /// <summary>
    /// Notes on every building that is not running this tick (suspended, on strike, without power or staff) when that was,
    /// so that the time it was stopped is not later read as its units being idle.
    /// </summary>
    public void RecordStoppedBuildings()
    {
        foreach (var building in BuildingsById.Values)
        {
            if (building.IsSuspendedForFunds || GetOperationalEfficiency(building) <= 0m)
            {
                building.LastStoppedAtTick = CurrentTick;
            }
        }
    }
}
