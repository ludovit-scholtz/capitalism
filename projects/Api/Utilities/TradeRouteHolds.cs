using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>
/// Room a purchasing unit holds for goods under way to it by trade route. The hold is read from the routes themselves, so
/// it ends with the route and there is nothing to release.
/// </summary>
public static class TradeRouteHolds
{
    public static bool TakesItem(BuildingUnit unit, Guid? resourceTypeId, Guid? productTypeId)
        => (unit.ResourceTypeId == resourceTypeId && unit.ProductTypeId == productTypeId)
            || (unit.ResourceTypeId is null && unit.ProductTypeId is null);

    /// <summary>
    /// A route in transit holds room, and is delivered on arrival, only while the buyer's order covers it: changing the lock,
    /// price, quality or item frees the room at once, and the goods go back. Own routes follow the item too, so that a unit
    /// switched to another item can buy it. An upgrade or a suspension may end before the goods arrive, so neither lets other
    /// sources into the room. Whether the buyer can pay is settled only on arrival, since balances move every tick: a buyer
    /// who cannot frees the room by lifting the order.
    /// </summary>
    /// <remarks>
    /// A route that stops holding also stops counting against the room for new routes, so that a dead route never blocks
    /// one the buyer now wants. A buyer who lifts an order and restores it can therefore be over-booked, and the later
    /// arrival goes back to its seller.
    /// </remarks>
    public static bool Holds(InterCityTradeRoute route, BuildingUnit unit, Building destination, Company seller, Company buyer)
        => unit.UnitType == UnitType.Purchase
            && destination.DestroyedAtUtc is null
            && TakesItem(unit, route.ResourceTypeId, route.ProductTypeId)
            && TradeRouteTerms.BuyerAccepts(
                unit, seller.PlayerId, seller.Id, buyer.PlayerId,
                route.ResourceTypeId, route.ProductTypeId, route.PricePerUnit, route.Quality);

    /// <summary>The quantity the unit holds room for, read outside a tick.</summary>
    public static async Task<decimal> HeldAsync(
        AppDbContext db, BuildingUnit unit, Building destination, CancellationToken cancellationToken = default)
    {
        var routes = await db.InterCityTradeRoutes.AsNoTracking()
            .Include(r => r.Company)
            .Where(r => r.DestinationBuildingUnitId == unit.Id && r.Status == TradeRouteStatus.InTransit)
            .ToListAsync(cancellationToken);
        if (routes.Count == 0)
            return 0m;

        var buyer = await db.Companies.AsNoTracking().FirstAsync(c => c.Id == destination.CompanyId, cancellationToken);
        return routes.Where(r => Holds(r, unit, destination, r.Company, buyer)).Sum(r => r.Quantity);
    }
}
