using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Types;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

public static partial class ProcurementPreviewService
{
    /// <summary>Whether another player's locked company publicly offers the item outside the buyer's city.</summary>
    private static async Task<bool> SellsFromAnotherCityAsync(
        AppDbContext db,
        Guid sellerCompanyId,
        Guid buyerCompanyId,
        Guid buyerCityId,
        Guid? resourceId,
        Guid? productId,
        decimal minQuality)
    {
        var buyerPlayerId = await db.Companies.Where(c => c.Id == buyerCompanyId).Select(c => c.PlayerId).FirstOrDefaultAsync();
        var offering = db.BuildingUnits.Where(u => u.UnitType == UnitType.B2BSales
            && u.SaleVisibility == "PUBLIC"
            && u.Building.CompanyId == sellerCompanyId
            && u.Building.Company.PlayerId != buyerPlayerId
            && u.Building.CityId != buyerCityId
            && !u.Building.IsSuspendedForFunds
            && u.Building.DestroyedAtUtc == null
            && ((u.ResourceTypeId == resourceId && u.ProductTypeId == productId)
                || db.Inventories.Any(i => i.BuildingUnitId == u.Id && i.Quantity > 0m
                    && i.ResourceTypeId == resourceId && i.ProductTypeId == productId)
                || (u.ResourceTypeId == null && u.ProductTypeId == null
                    && db.InterCityTradeRoutes.Any(r => r.SourceBuildingUnitId == u.Id && r.CompanyId == u.Building.CompanyId
                        && r.Status == TradeRouteStatus.InTransit
                        && r.ResourceTypeId == resourceId && r.ProductTypeId == productId))));
        var stock = db.Inventories.Where(i => i.Quantity > 0m && i.ResourceTypeId == resourceId && i.ProductTypeId == productId
            && offering.Any(u => u.Id == i.BuildingUnitId));

        // Goods below the buyer's minimum quality make no route; with nothing in stock yet, the seller may still produce them.
        return await stock.AnyAsync()
            ? await stock.AnyAsync(i => i.Quality >= minQuality)
            : await offering.AnyAsync();
    }

    private static async Task<decimal> ComputeItemWeightPerUnitAsync(
        AppDbContext db,
        Guid? resourceId,
        Guid? productId)
    {
        var resources = await db.ResourceTypes.AsNoTracking().ToListAsync();
        var products = await db.ProductTypes
            .AsNoTracking()
            .Include(product => product.Recipes)
            .ToListAsync();

        var resourceTypesById = resources.ToDictionary(resource => resource.Id);
        var productTypesById = products.ToDictionary(product => product.Id);
        var recipesByProduct = products.ToDictionary(product => product.Id, product => product.Recipes.ToList());

        return GlobalExchangeCalculator.ComputeItemWeightPerUnit(
            resourceId,
            productId,
            resourceTypesById,
            productTypesById,
            recipesByProduct);
    }
}
