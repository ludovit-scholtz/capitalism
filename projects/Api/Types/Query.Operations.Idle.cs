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

    private static readonly HashSet<string?> IdleProblemCodes = ["NO_INVENTORY", "NO_INPUTS", "NO_DEMAND", "UNCONFIGURED"];

    private static int GetIdleTicks(BuildingUnit unit, decimal stock, List<UnitMovement> history, long currentTick)
    {
        var lastActive = unit.UnitType == UnitType.PublicSales
            ? IsSoldOut(stock) ? LastTickHoldingAUnit(history) : history.Where(h => h.Outflow > 0m).Select(h => (long?)h.Tick).Max()
            : history.Select(h => (long?)h.Tick).Max();

        // A unit cannot have been idle for longer than it has existed in its present form.
        var idleSince = Math.Max(lastActive ?? 0L, unit.ConfiguredAtTick);
        return (int)Math.Clamp(currentTick - idleSince, 0L, MaxReportedIdleTicks);
    }

    /// <summary>
    /// When a shelf that is now empty last held a whole unit more: the movement since then adds up to one unit. Judged on
    /// the sum, so a slow seller counts and the endless tiny sales of a remainder do not.
    /// </summary>
    private static long? LastTickHoldingAUnit(List<UnitMovement> history)
    {
        var moved = 0m;
        foreach (var movement in history.OrderByDescending(h => h.Tick))
        {
            moved += movement.Inflow + movement.Outflow;
            if (moved >= 1m)
            {
                return movement.Tick;
            }
        }

        return null;
    }
}
