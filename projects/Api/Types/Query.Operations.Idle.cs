using Api.Data.Entities;

namespace Api.Types;

public sealed partial class Query
{
    /// <summary>
    /// Idle time is reported up to two in-game days. It must stay above the longest threshold of the dashboard advisor
    /// (<c>ADVISOR_THRESHOLDS</c> in the frontend), or that rule can never fire.
    /// </summary>
    internal const int MaxReportedIdleTicks = 48;

    private const int HealthyUnitMaxIdleTicks = 5;

    private sealed record UnitMovement(Guid UnitId, long Tick, decimal Inflow, decimal Outflow, decimal Consumed, decimal Produced);

    /// <summary>Sales take a share of the remaining stock, so an emptied shelf keeps a remainder below one unit.</summary>
    private static bool IsSoldOut(decimal stock) => stock < 1m;

    private static int GetIdleTicks(BuildingUnit unit, decimal stock, List<UnitMovement> history, long currentTick)
    {
        if (currentTick <= 0L)
        {
            return 0;
        }

        // Selling off the remainder of an empty shelf is not activity.
        var soldOutShelf = unit.UnitType == UnitType.PublicSales && IsSoldOut(stock);
        var lastActive = history
            .Where(h => !soldOutShelf || h.Inflow + h.Outflow >= 1m)
            .Select(h => (long?)h.Tick)
            .Max();

        return (int)Math.Min(lastActive is { } tick ? currentTick - tick : currentTick, MaxReportedIdleTicks);
    }
}
