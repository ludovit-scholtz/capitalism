using System.Globalization;
using Api.Data;
using Api.Data.Entities;
using Api.Types;
using Microsoft.EntityFrameworkCore;

namespace Api.Utilities;

/// <summary>A demolished building cannot be sold, so the offers waiting on it are closed and their money goes back.</summary>
public static class BuildingOfferRetirement
{
    public static async Task RetireAsync(AppDbContext db, Building building, long currentTick)
    {
        var offers = await db.BuildingSaleOffers
            .Where(offer => offer.BuildingId == building.Id && offer.Status == BuildingSaleOfferStatus.Pending)
            .ToListAsync();

        foreach (var offer in offers)
        {
            await Mutation.ReleaseOfferEscrowAsync(db, offer.BuyerCompanyId, offer.EscrowAmount, offer.EscrowCurrencyCode);
            offer.EscrowAmount = 0m;
            offer.Status = BuildingSaleOfferStatus.Rejected;
            offer.ResolvedAtUtc = DateTime.UtcNow;
            // A concurrency token: a buyer cancelling at the same moment cannot take the money a second time.
            offer.OfferVersion = Guid.NewGuid();
            PlayerNotificationService.Add(
                db,
                offer.BuyerPlayerId,
                PlayerNotificationType.BuildingOfferRejected,
                new NotificationText(
                    "offerClosed",
                    "Your offer was closed",
                    $"'{building.Name}' was demolished. Your offer of {offer.OfferedPrice.ToString("N2", CultureInfo.InvariantCulture)} {offer.EscrowCurrencyCode} is closed and the money is back in your account.",
                    new { building = building.Name, price = NotificationArgs.Money(offer.OfferedPrice), currency = offer.EscrowCurrencyCode }),
                currentTick,
                offer.BuyerCompanyId,
                building.Id);
        }
    }
}
