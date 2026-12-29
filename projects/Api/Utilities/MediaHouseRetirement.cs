using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>Tells advertisers that the media house they booked no longer stands. Their bookings cost nothing from then on.</summary>
public static class MediaHouseRetirement
{
    public static async Task NotifyAdvertisersAsync(AppDbContext db, Building ruin, long currentTick)
    {
        if (ruin.Type != BuildingType.MediaHouse)
        {
            return;
        }

        var advertisers = await db.BuildingUnits.AsNoTracking()
            .Where(unit => unit.MediaHouseBuildingId == ruin.Id && unit.UnitType == UnitType.Marketing && unit.BuildingId != ruin.Id)
            .Select(unit => new { unit.Building.CompanyId, unit.Building.Company.PlayerId })
            .Distinct()
            .ToListAsync();
        foreach (var advertiser in advertisers.DistinctBy(advertiser => advertiser.PlayerId))
        {
            PlayerNotificationService.Add(
                db,
                advertiser.PlayerId,
                PlayerNotificationType.MediaCampaignStopped,
                "Advertising stopped",
                $"{ruin.Name} no longer stands, so your campaigns booked with it are stopped and cost nothing. Choose another media house.",
                currentTick,
                advertiser.CompanyId,
                severity: PlayerNotificationSeverity.Warning,
                relatedEntityType: "BUILDING",
                relatedEntityId: ruin.Id);
        }
    }
}
