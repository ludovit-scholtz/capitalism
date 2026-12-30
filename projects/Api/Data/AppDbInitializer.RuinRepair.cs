using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>
    /// Buildings demolished before #787 kept their sell orders, energy offers and supply contracts, which would now be
    /// shown to buyers and never filled, and purchase offers made on them kept the buyer's money. They end once;
    /// demolition ends them itself since.
    /// </summary>
    internal static async Task RetireRuinSalesAsync(AppDbContext db)
    {
        var ruins = await db.Buildings.AsNoTracking()
            .Where(building => building.DestroyedAtUtc != null)
            .Select(building => building.Id)
            .ToListAsync();
        if (ruins.Count == 0)
        {
            return;
        }

        foreach (var order in await db.ExchangeOrders
            .Where(order => order.IsActive && ruins.Contains(order.ExchangeBuildingId)).ToListAsync())
        {
            order.IsActive = false;
        }

        foreach (var listing in await db.EnergyListings
            .Where(listing => listing.IsActive && ruins.Contains(listing.BuildingId)).ToListAsync())
        {
            listing.IsActive = false;
            listing.CancelledAtUtc = DateTime.UtcNow;
        }

        foreach (var building in await db.Buildings
            .Where(building => building.DestroyedAtUtc != null
                && (building.IsUnderConstruction || building.IsForSale || building.BaseCapitalDeposited || building.IsAdvertisingActive))
            .ToListAsync())
        {
            building.BaseCapitalDeposited = false;
            building.IsAdvertisingActive = false;
            (building.IsUnderConstruction, building.ConstructionCompletesAtTick) = (false, null);
            (building.IsForSale, building.AskingPrice, building.ListedAtUtc) = (false, null, null);
        }

        var unitIds = await db.BuildingUnits
            .Where(unit => ruins.Contains(unit.BuildingId)).Select(unit => unit.Id).ToListAsync();
        var currentTick = await db.GameStates.AsNoTracking().OrderBy(state => state.Id).Select(state => state.CurrentTick).FirstOrDefaultAsync();
        await SupplyContractRetirement.CancelOpenAsync(db, unitIds, currentTick);
        foreach (var ruin in await db.Buildings.AsNoTracking()
            .Where(building => building.DestroyedAtUtc != null && building.Type == BuildingType.MediaHouse).ToListAsync())
        {
            await MediaHouseRetirement.NotifyAdvertisersAsync(db, ruin, currentTick);
        }

        foreach (var ruin in await db.Buildings.AsNoTracking()
            .Where(building => building.DestroyedAtUtc != null
                && db.BuildingSaleOffers.Any(offer => offer.BuildingId == building.Id && offer.Status == BuildingSaleOfferStatus.Pending))
            .ToListAsync())
        {
            await BuildingOfferRetirement.RetireAsync(db, ruin, currentTick);
        }

        await db.SaveChangesAsync();

        // Saved bank by bank, so the next one sees the accounts just opened.
        foreach (var bank in await db.Buildings
            .Where(building => building.DestroyedAtUtc != null && building.Type == BuildingType.Bank)
            .ToListAsync())
        {
            await CustomerDeposits.ReturnAllAsync(db, bank, currentTick);
            await db.SaveChangesAsync();
        }
    }
}
