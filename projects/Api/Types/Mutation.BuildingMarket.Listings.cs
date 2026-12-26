using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>
    /// What the seller arranged with others ends with the sale: the energy offer, supply contracts shipping from the building
    /// (a seller may cancel those at no fee anyway), the vendor locks of purchasing units, marketing budgets and media house
    /// campaigns. The last three would otherwise charge the new owner. Queued configurations are cleared too, or applying one
    /// would restore them.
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

        var openContracts = await db.SupplyContracts
            .Where(contract =>
                (contract.Status == SupplyContractStatus.Pending || contract.Status == SupplyContractStatus.Active)
                && db.BuildingUnits.Any(unit => unit.Id == contract.SellerBuildingUnitId && unit.BuildingId == buildingId))
            .ToListAsync();
        var currentTick = await GetCurrentTickAsync(db);
        foreach (var contract in openContracts)
        {
            contract.Status = SupplyContractStatus.Cancelled;
            contract.CancelledAtTick = currentTick;
            contract.CancelledAtUtc = DateTime.UtcNow;
        }

        var campaigns = await db.MediaHouseUnits
            .Where(unit => unit.BuildingId == buildingId && unit.IsActive)
            .ToListAsync();
        foreach (var campaign in campaigns)
        {
            campaign.IsActive = false;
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
