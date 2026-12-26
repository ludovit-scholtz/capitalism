using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>
    /// What the seller arranged with others goes with the sale: the energy offer, the vendor locks of purchasing units and
    /// the budgets and media houses of marketing units, all of which would otherwise charge the new owner. Queued
    /// configurations are cleared too, or applying one would restore them.
    /// </summary>
    private static async Task RetireSellerArrangementsAsync(AppDbContext db, Guid buildingId)
    {
        var listings = await db.EnergyListings
            .Where(listing => listing.BuildingId == buildingId && listing.IsActive)
            .ToListAsync();

        foreach (var listing in listings)
        {
            listing.IsActive = false;
            listing.CancelledAtUtc = DateTime.UtcNow;
        }

        var units = await db.BuildingUnits
            .Where(unit => unit.BuildingId == buildingId && unit.VendorLockCompanyId != null)
            .ToListAsync();
        foreach (var unit in units)
        {
            unit.VendorLockCompanyId = null;
        }

        var marketingUnits = await db.BuildingUnits
            .Where(unit => unit.BuildingId == buildingId && unit.UnitType == UnitType.Marketing)
            .ToListAsync();
        foreach (var unit in marketingUnits)
        {
            unit.Budget = null;
            unit.MediaHouseBuildingId = null;
        }

        var plannedMarketingUnits = await db.BuildingConfigurationPlanUnits
            .Where(unit => unit.BuildingConfigurationPlan.BuildingId == buildingId && unit.UnitType == UnitType.Marketing)
            .ToListAsync();
        foreach (var unit in plannedMarketingUnits)
        {
            unit.Budget = null;
            unit.MediaHouseBuildingId = null;
        }

        var plannedUnits = await db.BuildingConfigurationPlanUnits
            .Where(unit => unit.BuildingConfigurationPlan.BuildingId == buildingId && unit.VendorLockCompanyId != null)
            .ToListAsync();
        foreach (var unit in plannedUnits)
        {
            unit.VendorLockCompanyId = null;
        }
    }
}
