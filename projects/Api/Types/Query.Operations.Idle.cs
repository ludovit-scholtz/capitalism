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

    private sealed record UnitMovement(Guid UnitId, long Tick, decimal Inflow, decimal Outflow, decimal Produced, decimal Consumed);

    /// <summary>Sales take a share of the remaining stock, so an emptied shelf keeps a remainder below one unit.</summary>
    private static bool IsSoldOut(decimal stock) => stock < 1m;

    /// <summary>The least that must arrive or sell within the status window to count as supply rather than leftovers.</summary>
    private const decimal SteadyTrickle = 0.1m;

    private const int StatusWindowTicks = 5;

    private const decimal SizeableDelivery = 0.5m;

    private static readonly HashSet<string?> IdleProblemCodes = ["NO_INVENTORY", "NO_INPUTS", "NO_DEMAND", "UNCONFIGURED"];

    /// <summary>For a unit without a problem: ticks since it last moved anything, looking a few ticks back.</summary>
    private static int GetRecentIdleTicks(List<UnitMovement> history, long currentTick) =>
        (int)Math.Clamp(currentTick - history.Select(h => h.Tick).DefaultIfEmpty(0L).Max(), 0L, HealthyUnitMaxIdleTicks);

    private static int GetIdleTicks(BuildingUnit unit, decimal stock, List<UnitMovement> history, long currentTick)
    {
        // A factory is idle while it makes nothing: a delivery too small for a batch does not count as work.
        var lastActive = unit.UnitType == UnitType.Manufacturing
                ? history.Where(h => h.Produced > 0m || h.Consumed > 0m).Select(h => (long?)h.Tick).Max()
            : unit.UnitType != UnitType.PublicSales ? history.Select(h => (long?)h.Tick).Max()
            : IsSoldOut(stock) ? LastTickHoldingAUnit(stock, history)
            : LastSaleOrRestock(stock, history);

        // A unit cannot have been idle for longer than it has existed in its present form and been able to run.
        var idleSince = Math.Max(lastActive ?? 0L, unit.ConfiguredAtTick);
        return (int)Math.Clamp(currentTick - idleSince, 0L, MaxReportedIdleTicks);
    }

    /// <summary>
    /// When a shelf that is now empty last held a whole unit, received one, or was fed a real trickle. Judged on the net
    /// change of its stock, so a slow seller counts, while the endless tiny sales of a remainder do not.
    /// </summary>
    private static long? LastTickHoldingAUnit(decimal stock, List<UnitMovement> history)
    {
        var held = stock;
        foreach (var movement in history.OrderByDescending(h => h.Tick))
        {
            held += movement.Outflow - movement.Inflow; // what the shelf held before this tick
            // A steady trickle sold as it arrived was supply too, judged over the same window as the status.
            if (held >= 1m || movement.Inflow >= 1m || (movement.Inflow > 0m && WasTrickleFed(history, movement.Tick)))
            {
                return movement.Tick;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether the delivery at <paramref name="tick"/> was real supply that then sold: one of a regular run (another came
    /// within the status window before it), or a sizeable part of a unit. An odd sliver does not restart the idle clock.
    /// </summary>
    private static bool WasTrickleFed(List<UnitMovement> history, long tick)
    {
        // Reaches one tick further back than the status window, so deliveries exactly a window apart form a run.
        var deliveries = history.Where(h => h.Inflow > 0m && h.Tick <= tick && h.Tick >= tick - StatusWindowTicks).ToList();
        var delivered = deliveries.Sum(h => h.Inflow);
        if (delivered < SteadyTrickle || (deliveries.Count < 2 && delivered < SizeableDelivery))
        {
            return false;
        }

        // Sales run before deliveries in a tick, so what arrives sells in the ticks after.
        var first = deliveries.Min(h => h.Tick);
        return history.Where(h => h.Tick > first && h.Tick < tick + StatusWindowTicks).Sum(h => h.Outflow) >= SteadyTrickle;
    }

    /// <summary>
    /// Since when a stocked shelf has had goods it did not sell: its last sale, or the delivery that refilled it after it
    /// ran empty, so that the empty spell does not count as time without demand. A top-up of a stocked shelf changes nothing.
    /// </summary>
    private static long? LastSaleOrRestock(decimal stock, List<UnitMovement> history)
    {
        var held = stock;
        foreach (var movement in history.OrderByDescending(h => h.Tick))
        {
            if (movement.Outflow > 0m)
            {
                return movement.Tick;
            }

            held -= movement.Inflow; // what the shelf held before this delivery
            if (movement.Inflow > 0m && IsSoldOut(held))
            {
                return movement.Tick;
            }
        }

        return null;
    }
}
