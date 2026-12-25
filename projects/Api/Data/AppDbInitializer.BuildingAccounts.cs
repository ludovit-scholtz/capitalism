using Microsoft.EntityFrameworkCore;

namespace Api.Data;

public sealed partial class AppDbInitializer
{
    /// <summary>
    /// A building sold before the sale cleared its assigned account still points at the seller's one, which the new owner
    /// must neither see nor spend. Its energy listing stayed on the market too, although it no longer sells.
    /// </summary>
    internal static async Task ClearForeignBuildingAccountsAsync(AppDbContext db)
    {
        var buildings = await db.Buildings
            .Where(building => building.BankAccountId != null
                && db.BankAccounts.Any(account => account.Id == building.BankAccountId && account.CompanyId != building.CompanyId))
            .ToListAsync();

        foreach (var building in buildings)
        {
            building.BankAccountId = null;
            building.ConcurrencyToken = Guid.NewGuid();
        }

        var listings = await db.EnergyListings
            .Where(listing => listing.IsActive && listing.CompanyId != listing.Building.CompanyId)
            .ToListAsync();
        foreach (var listing in listings)
        {
            listing.IsActive = false;
            listing.CancelledAtUtc = DateTime.UtcNow;
        }

        await db.SaveChangesAsync();
    }
}
