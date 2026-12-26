using Api.Data.Entities;
using Api.Utilities;

namespace Api.Engine;

/// <summary>The tick's view of <see cref="TradeRouteHolds"/>.</summary>
public sealed partial class TickContext
{
    private ILookup<Guid, InterCityTradeRoute>? _routesUnderWayByUnit;

    private decimal GetHeldForDelivery(BuildingUnit unit)
    {
        if (unit.UnitType != UnitType.Purchase)
        {
            return 0m;
        }

        // Tracked entities: a route that arrives during this tick changes status and stops holding.
        _routesUnderWayByUnit ??= Db.InterCityTradeRoutes
            .Where(route => route.Status == TradeRouteStatus.InTransit)
            .ToList()
            .ToLookup(route => route.DestinationBuildingUnitId);

        return _routesUnderWayByUnit[unit.Id]
            .Where(route => route.Status == TradeRouteStatus.InTransit && Holds(route, unit))
            .Sum(route => route.Quantity);
    }

    private bool Holds(InterCityTradeRoute route, BuildingUnit unit)
        => !UnitsUnderUpgrade.Contains(unit.Id)
            && BuildingsById.TryGetValue(route.DestinationBuildingId, out var destination)
            && CompaniesById.TryGetValue(route.CompanyId, out var seller)
            && CompaniesById.TryGetValue(destination.CompanyId, out var buyer)
            && TradeRouteHolds.Holds(route, unit, destination, seller, buyer);
}
