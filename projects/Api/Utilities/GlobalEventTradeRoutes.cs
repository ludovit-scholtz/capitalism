using Api.Data.Entities;
using Api.Engine;

namespace Api.Utilities;

/// <summary>What the running global events do to the cost of shipping by trade route.</summary>
public static class GlobalEventTradeRoutes
{
    /// <summary>The combined multiplier of the events still within their window at <paramref name="tick"/>.</summary>
    public static decimal Multiplier(IEnumerable<GlobalEvent> activeEvents, long tick)
        => Math.Clamp(
            activeEvents.Where(e => e.StartTick + e.DurationTicks > tick).Aggregate(1m, (acc, next) => acc * next.TradeRouteMultiplier),
            GameConstants.MarketEventMultiplierMin,
            GameConstants.MarketEventMultiplierMax);
}
