using Api.Data.Entities;
using Api.Utilities;

namespace Api.Engine;

/// <summary>
/// Room a purchasing unit holds for goods under way to it by trade route. The hold is read from the routes themselves, so
/// it ends with the route and there is nothing to release.
/// </summary>
public sealed partial class TickContext
{
    private List<InterCityTradeRoute>? _routesUnderWay;

    /// <summary>
    /// Quantity on its way to the unit. A route the buyer would no longer accept holds nothing, so that changing the order
    /// frees the room at once.
    /// </summary>
    private decimal GetHeldForDelivery(BuildingUnit unit)
    {
        if (unit.UnitType != UnitType.Purchase)
        {
            return 0m;
        }

        // Tracked entities: a route that arrives during this tick changes status and stops holding.
        _routesUnderWay ??= Db.InterCityTradeRoutes.Where(route => route.Status == TradeRouteStatus.InTransit).ToList();

        return _routesUnderWay
            .Where(route => route.DestinationBuildingUnitId == unit.Id && route.Status == TradeRouteStatus.InTransit)
            .Where(route => IsStillOrdered(route, unit))
            .Sum(route => route.Quantity);
    }

    private bool IsStillOrdered(InterCityTradeRoute route, BuildingUnit unit)
        => BuildingsById.TryGetValue(route.DestinationBuildingId, out var destination)
            && destination.DestroyedAtUtc is null
            && !destination.IsSuspendedForFunds
            && CompaniesById.TryGetValue(route.CompanyId, out var seller)
            && CompaniesById.TryGetValue(destination.CompanyId, out var buyer)
            && TradeRouteTerms.BuyerAccepts(
                unit, seller.PlayerId, seller.Id, buyer.PlayerId,
                route.ResourceTypeId, route.ProductTypeId, route.PricePerUnit, route.Quality);
}
