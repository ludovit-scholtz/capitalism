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
    /// PUBLIC are listed; stock levels are not disclosed.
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
                && u.ProductTypeId == productTypeId
                && u.ResourceTypeId == resourceTypeId
                && u.Building.CityId != destination.CityId
                && !u.Building.IsSuspendedForFunds
                && u.Building.Company.PlayerId != userId)
            .Include(u => u.Building).ThenInclude(b => b.City)
            .Include(u => u.Building).ThenInclude(b => b.Company)
            .OrderBy(u => u.Building.Company.Name)
            .ThenBy(u => u.Building.Name)
            .ThenBy(u => u.Id)
            .ToListAsync();

        // One offer per building, at its lowest price.
        return units
            .GroupBy(u => u.BuildingId)
            .Select(group => group.OrderBy(u => u.MinPrice ?? decimal.MaxValue).First())
            .Select(u => new TradeRouteSeller(
                u.Building.CompanyId,
                u.Building.Company.Name,
                u.BuildingId,
                u.Building.Name,
                u.Building.City?.Name ?? string.Empty,
                u.Building.City?.CurrencyCode ?? "EUR",
                u.MinPrice,
                TradeRoutePhase.ComputeTransitTicks(GlobalExchangeCalculator.ComputeDistanceKm(
                    u.Building.Latitude, u.Building.Longitude, destination.Latitude, destination.Longitude))))
            .ToList();
    }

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
                && !i.BuildingUnit.Building.IsSuspendedForFunds)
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
                i.ProductTypeId,
                i.ResourceTypeId,
                i.ProductType?.Name ?? i.ResourceType?.Name ?? string.Empty,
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
                && u.ProductTypeId == productTypeId
                && u.ResourceTypeId == resourceTypeId
                && u.Building.CityId != sourceCityId
                && !u.Building.IsSuspendedForFunds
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
    long TransitTicks);

public record TradeRouteSource(
    Guid CompanyId,
    string CompanyName,
    Guid BuildingId,
    string BuildingName,
    string CityName,
    string CurrencyCode,
    Guid UnitId,
    Guid? ProductTypeId,
    Guid? ResourceTypeId,
    string ItemName,
    decimal Quantity,
    decimal Quality);

/// <summary>A place a route can end. Price and quality limits are set only for another player's unit.</summary>
public record TradeRouteDestination(
    Guid BuildingId,
    Guid UnitId,
    string BuildingName,
    string CompanyName,
    string CityName,
    string CurrencyCode,
    bool IsOwn,
    decimal? MaxPrice,
    decimal? MinQuality);
