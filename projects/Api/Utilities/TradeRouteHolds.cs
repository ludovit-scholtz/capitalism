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
    /// <summary>
    /// A route in transit holds room as long as the buyer's order covers it: changing the lock, price, quality or item frees
    /// the room at once. Whether the buyer can pay is settled on arrival, not here, since balances move every tick. An
    /// upgrade or a suspension may end before the goods arrive, so neither lets other sources into the room.
    /// </summary>
    public static bool Holds(InterCityTradeRoute route, BuildingUnit unit, Building destination, Company seller, Company buyer)
        => unit.UnitType == UnitType.Purchase
            && destination.DestroyedAtUtc is null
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
