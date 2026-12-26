using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>
    /// What the seller arranged with others goes with the sale: the energy offer, and the vendor locks of purchasing units,
    /// which would otherwise let that vendor charge the new owner (<see cref="Utilities.TradeRouteTerms"/>). Queued
    /// configurations are cleared too, or applying one would restore a lock.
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

        var plannedUnits = await db.BuildingConfigurationPlanUnits
            .Where(unit => unit.BuildingConfigurationPlan.BuildingId == buildingId && unit.VendorLockCompanyId != null)
            .ToListAsync();
        foreach (var unit in plannedUnits)
        {
            unit.VendorLockCompanyId = null;
        }
    }
}
