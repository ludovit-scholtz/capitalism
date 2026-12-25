using Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>The seller's energy offer goes with the sale; the new owner lists the plant themselves.</summary>
    private static async Task RetireEnergyListingsAsync(AppDbContext db, Guid buildingId)
    {
        var listings = await db.EnergyListings
            .Where(listing => listing.BuildingId == buildingId && listing.IsActive)
            .ToListAsync();

        foreach (var listing in listings)
        {
            listing.IsActive = false;
            listing.CancelledAtUtc = DateTime.UtcNow;
        }
    }
}
