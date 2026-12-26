using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Engine.Phases;
using Api.Security;
using Api.Utilities;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

/// <summary>What the trade route screens offer: sellers a buyer can order from, and where a seller can ship to.</summary>
public sealed partial class Query
{
    /// <summary>
    /// Other players' sales units in other cities that offer the item to the public. Only units whose owner set them to
    /// PUBLIC are listed. Quantities are not disclosed; being listed by stock alone shows that the unit holds the item.
    /// </summary>
    [Authorize]
    public async Task<List<TradeRouteSeller>> GetTradeRouteSellers(
        Guid destinationBuildingId,
        Guid? productTypeId,
        Guid? resourceTypeId,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization)
    {
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var destination = await db.Buildings.AsNoTracking()
            .Include(b => b.Company)
            .Include(b => b.City)
            .FirstOrDefaultAsync(b => b.Id == destinationBuildingId);
        if (destination is null || destination.Company.PlayerId != userId)
            throw objectAuthorization.Deny(
                userId,
                "building",
                destinationBuildingId,
                destination is null ? ObjectAuthorizationService.NotFoundReason : ObjectAuthorizationService.NotOwnedReason);

        if (productTypeId.HasValue == resourceTypeId.HasValue)
            return [];

        var units = await db.BuildingUnits.AsNoTracking()
            .Where(u => u.UnitType == UnitType.B2BSales
                && u.SaleVisibility == "PUBLIC"
                // The sales unit editor offers products only, so what a unit holds counts as much as what it is set to.
                && ((u.ProductTypeId == productTypeId && u.ResourceTypeId == resourceTypeId)
                    || db.Inventories.Any(i => i.BuildingUnitId == u.Id && i.Quantity > 0m
                        && i.ProductTypeId == productTypeId && i.ResourceTypeId == resourceTypeId)
                    // A seller whose whole stock is under way is still the seller, unless the unit now sells something else.
                    || (u.ProductTypeId == null && u.ResourceTypeId == null
                        && db.InterCityTradeRoutes.Any(r => r.SourceBuildingUnitId == u.Id && r.CompanyId == u.Building.CompanyId
                            && r.Status == TradeRouteStatus.InTransit
                            && r.ProductTypeId == productTypeId && r.ResourceTypeId == resourceTypeId)))
                && u.Building.DestroyedAtUtc == null
                && u.Building.CityId != destination.CityId
                && !u.Building.IsSuspendedForFunds
                && u.Building.Company.PlayerId != userId)
            .Include(u => u.Building).ThenInclude(b => b.City)
            .Include(u => u.Building).ThenInclude(b => b.Company)
            .OrderBy(u => u.Building.Company.Name)
            .ThenBy(u => u.Building.Name)
            .ThenBy(u => u.Id)
            .ToListAsync();

        var currency = destination.City?.CurrencyCode ?? "EUR";
        var rates = await FxRateHelper.BuildEurRatesLookupAsync(
            db, units.Select(u => u.Building.City?.CurrencyCode ?? "EUR").Append(currency));

        // One offer per building, at its lowest price.
        return units
            .GroupBy(u => u.BuildingId)
            .Select(group => group.OrderBy(u => AskingPrice(u, productTypeId, resourceTypeId) ?? decimal.MaxValue).First())
            .Select(u => new TradeRouteSeller(
                u.Building.CompanyId,
                u.Building.Company.Name,
                u.BuildingId,
                u.Building.Name,
                u.Building.City?.Name ?? string.Empty,
                u.Building.City?.CurrencyCode ?? "EUR",
                AskingPrice(u, productTypeId, resourceTypeId),
                AskingPrice(u, productTypeId, resourceTypeId) is { } price
                    ? Math.Round(FxRateHelper.ConvertAmount(price, u.Building.City?.CurrencyCode ?? "EUR", currency, rates), 2)
                    : null,
                currency,
                TradeRoutePhase.ComputeTransitTicks(GlobalExchangeCalculator.ComputeDistanceKm(
                    u.Building.Latitude, u.Building.Longitude, destination.Latitude, destination.Longitude))))
            .ToList();
    }

    /// <summary>A unit listed for stock left over from another item has no price for this one.</summary>
    private static decimal? AskingPrice(BuildingUnit unit, Guid? productTypeId, Guid? resourceTypeId)
        => unit.ProductTypeId == productTypeId && unit.ResourceTypeId == resourceTypeId ? unit.MinPrice : null;

    /// <summary>The caller's sales units that hold goods a route can take.</summary>
    [Authorize]
    public async Task<List<TradeRouteSource>> GetMyTradeRouteSources(
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor)
    {
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var stock = await db.Inventories.AsNoTracking()
            .Where(i => i.Quantity > 0m
                && i.BuildingUnit != null
                && i.BuildingUnit.UnitType == UnitType.B2BSales
                && i.BuildingUnit.Building.Company.PlayerId == userId
                && !i.BuildingUnit.Building.IsSuspendedForFunds
                && i.BuildingUnit.Building.DestroyedAtUtc == null)
            .Include(i => i.BuildingUnit!).ThenInclude(u => u.Building).ThenInclude(b => b.City)
            .Include(i => i.BuildingUnit!).ThenInclude(u => u.Building).ThenInclude(b => b.Company)
            .Include(i => i.ProductType)
            .Include(i => i.ResourceType)
            .ToListAsync();

        return stock
            .Select(i => new TradeRouteSource(
                i.BuildingUnit!.Building.CompanyId,
                i.BuildingUnit.Building.Company.Name,
                i.BuildingUnit.BuildingId,
                i.BuildingUnit.Building.Name,
                i.BuildingUnit.Building.City?.Name ?? string.Empty,
                i.BuildingUnit.Building.City?.CurrencyCode ?? "EUR",
                i.BuildingUnit.Id,
                i.BuildingUnit.GridX,
                i.BuildingUnit.GridY,
                i.ProductTypeId,
                i.ResourceTypeId,
                i.ProductType?.Name ?? i.ResourceType?.Name ?? string.Empty,
                i.ProductType?.Slug ?? i.ResourceType?.Slug ?? string.Empty,
                i.Quantity,
                i.Quality))
            .OrderBy(s => s.CompanyName).ThenBy(s => s.BuildingName).ThenBy(s => s.ItemName).ThenBy(s => s.UnitId)
            .ToList();
    }

    /// <summary>
    /// Purchasing units in other cities that would take this item from the sales unit: the caller's own, and other
    /// players' units that locked the selling company (see <see cref="TradeRouteTerms.BuyerAccepts"/>).
    /// </summary>
    [Authorize]
    public async Task<List<TradeRouteDestination>> GetTradeRouteDestinations(
        Guid sourceBuildingUnitId,
        Guid? productTypeId,
        Guid? resourceTypeId,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization)
    {
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var source = await db.BuildingUnits.AsNoTracking()
            .Include(u => u.Building).ThenInclude(b => b.Company)
            .FirstOrDefaultAsync(u => u.Id == sourceBuildingUnitId);
        if (source is null || source.Building.Company.PlayerId != userId)
            throw objectAuthorization.Deny(
                userId,
                "building_unit",
                sourceBuildingUnitId,
                source is null ? ObjectAuthorizationService.NotFoundReason : ObjectAuthorizationService.NotOwnedReason);

        if (productTypeId.HasValue == resourceTypeId.HasValue)
            return [];

        var sellerCompanyId = source.Building.CompanyId;
        var sourceCityId = source.Building.CityId;
        var units = await db.BuildingUnits.AsNoTracking()
            .Where(u => u.UnitType == UnitType.Purchase
                // The caller's own empty units take any item.
                && ((u.ProductTypeId == productTypeId && u.ResourceTypeId == resourceTypeId)
                    || (u.ProductTypeId == null && u.ResourceTypeId == null && u.Building.Company.PlayerId == userId))
                && u.Building.CityId != sourceCityId
                && !u.Building.IsSuspendedForFunds
                && u.Building.DestroyedAtUtc == null
                && (u.Building.Company.PlayerId == userId
                    || (u.VendorLockCompanyId == sellerCompanyId
                        && u.MaxPrice != null
                        && u.PurchaseSource != "EXCHANGE")))
            .Include(u => u.Building).ThenInclude(b => b.City)
            .Include(u => u.Building).ThenInclude(b => b.Company)
            .OrderBy(u => u.Building.Company.Name)
            .ThenBy(u => u.Building.Name)
            .ThenBy(u => u.Id)
            .ToListAsync();

        return units
            .Select(u =>
            {
                var isOwn = u.Building.Company.PlayerId == userId;
                return new TradeRouteDestination(
                    u.BuildingId,
                    u.Id,
                    u.GridX,
                    u.GridY,
                    u.Building.Name,
                    u.Building.Company.Name,
                    u.Building.City?.Name ?? string.Empty,
                    u.Building.City?.CurrencyCode ?? "EUR",
                    isOwn,
                    isOwn ? null : u.MaxPrice,
                    isOwn ? null : u.MinQuality);
            })
            .ToList();
    }
}

public record TradeRouteSeller(
    Guid CompanyId,
    string CompanyName,
    Guid BuildingId,
    string BuildingName,
    string CityName,
    string CurrencyCode,
    decimal? MinPrice,
    decimal? MinPriceInDestinationCurrency,
    string DestinationCurrencyCode,
    long TransitTicks);

public record TradeRouteSource(
    Guid CompanyId,
    string CompanyName,
    Guid BuildingId,
    string BuildingName,
    string CityName,
    string CurrencyCode,
    Guid UnitId,
    int GridX,
    int GridY,
    Guid? ProductTypeId,
    Guid? ResourceTypeId,
    string ItemName,
    string ItemSlug,
    decimal Quantity,
    decimal Quality);

/// <summary>A place a route can end. Price and quality limits are set only for another player's unit.</summary>
public record TradeRouteDestination(
    Guid BuildingId,
    Guid UnitId,
    int GridX,
    int GridY,
    string BuildingName,
    string CompanyName,
    string CityName,
    string CurrencyCode,
    bool IsOwn,
    decimal? MaxPrice,
    decimal? MinQuality);
