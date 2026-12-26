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
    /// Whether a route in transit holds room: only one its delivery would accept today. A route the buyer no longer orders
    /// or cannot pay for holds nothing.
    /// </summary>
    public static bool Holds(
        InterCityTradeRoute route, BuildingUnit unit, Building destination, Company seller, Company buyer, decimal buyerFunds)
        => unit.UnitType == UnitType.Purchase
            && destination.DestroyedAtUtc is null
            && !destination.IsSuspendedForFunds
            && TradeRouteTerms.BuyerAccepts(
                unit, seller.PlayerId, seller.Id, buyer.PlayerId,
                route.ResourceTypeId, route.ProductTypeId, route.PricePerUnit, route.Quality)
            && (seller.Id == buyer.Id || buyerFunds >= route.Quantity * route.PricePerUnit);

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
        var currency = await db.Cities.Where(c => c.Id == destination.CityId).Select(c => c.CurrencyCode).FirstAsync(cancellationToken);
        var accounts = await db.BankAccounts.AsNoTracking()
            .Where(a => a.CompanyId == buyer.Id && a.CurrencyCode == currency && a.ClosedAtUtc == null)
            .ToListAsync(cancellationToken);
        var funds = CompanyBankingService.GetAvailableBalance(accounts.Where(a => !a.IsBankDeposit).ToList());

        return routes.Where(r => Holds(r, unit, destination, r.Company, buyer, funds)).Sum(r => r.Quantity);
    }
}
