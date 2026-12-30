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
        // A booking still waiting in a queued layout is as dead as one that runs.
        var queued = await db.BuildingConfigurationPlanUnits.AsNoTracking()
            .Where(unit => unit.MediaHouseBuildingId == ruin.Id && unit.UnitType == UnitType.Marketing)
            .Select(unit => new { unit.BuildingConfigurationPlan.Building.CompanyId, unit.BuildingConfigurationPlan.Building.Company.PlayerId })
            .Distinct()
            .ToListAsync();
        // Told once: the startup repair asks again on every start.
        var told = await db.PlayerNotifications.AsNoTracking()
            .Where(n => n.Type == PlayerNotificationType.MediaCampaignStopped && n.RelatedEntityId == ruin.Id)
            .Select(n => n.PlayerId)
            .ToListAsync();
        foreach (var advertiser in advertisers.Concat(queued)
            .DistinctBy(advertiser => advertiser.PlayerId)
            .Where(advertiser => !told.Contains(advertiser.PlayerId)))
        {
            PlayerNotificationService.Add(
                db,
                advertiser.PlayerId,
                PlayerNotificationType.MediaCampaignStopped,
                new NotificationText(
                    "advertisingStopped",
                    "Advertising stopped",
                    $"{ruin.Name} no longer stands, so your campaigns booked with it are stopped and cost nothing. Choose another media house.",
                    new { mediaHouse = ruin.Name }),
                currentTick,
                advertiser.CompanyId,
                severity: PlayerNotificationSeverity.Warning,
                relatedEntityType: "BUILDING",
                relatedEntityId: ruin.Id);
        }
    }
}
