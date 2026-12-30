using System.Globalization;
using Api.Data;
using Api.Data.Entities;
using Api.Utilities;

namespace Api.Types;

public sealed partial class Mutation
{
    private static void NotifyOfferSoldElsewhere(
        AppDbContext db, BuildingSaleOffer rejected, Building building, string currencyCode, long currentTick)
    {
        PlayerNotificationService.Add(
            db,
            rejected.BuyerPlayerId,
            PlayerNotificationType.BuildingOfferRejected,
            new NotificationText(
                "offerSoldElsewhere",
                "Your offer was not accepted",
                $"Your offer of {rejected.OfferedPrice.ToString("N2", CultureInfo.InvariantCulture)} {currencyCode} for {building.Name} was not accepted (building sold to another buyer).",
                new { price = decimal.Round(rejected.OfferedPrice, 2), currency = currencyCode, building = building.Name }),
            currentTick,
            buildingId: building.Id);
    }

    private static void NotifySaleParties(
        AppDbContext db,
        BuildingSaleOffer offer,
        Guid userId,
        Building building,
        string currencyCode,
        decimal salePrice,
        decimal debtPaidInLoanCurrency,
        string debtCurrencyCode,
        decimal sellerNetProceeds,
        long currentTick)
    {
        // Notify seller
        var saleArgs = new
        {
            building = building.Name,
            buyer = offer.BuyerCompany.Name,
            price = decimal.Round(salePrice, 2),
            currency = currencyCode,
            debt = decimal.Round(debtPaidInLoanCurrency, 2),
            debtCurrency = debtCurrencyCode,
            proceeds = decimal.Round(sellerNetProceeds, 2),
        };
        var soldMessage = $"Your building {building.Name} was sold to {offer.BuyerCompany.Name} for {salePrice.ToString("N2", CultureInfo.InvariantCulture)} {currencyCode}.";
        PlayerNotificationService.Add(
            db,
            userId,
            PlayerNotificationType.BuildingSoldSuccessfully,
            debtPaidInLoanCurrency > 0m
                ? new NotificationText(
                    "buildingSoldWithDebt",
                    "Building sold",
                    $"{soldMessage} Debt settlement: {debtPaidInLoanCurrency.ToString("N2", CultureInfo.InvariantCulture)} {debtCurrencyCode}. Net proceeds: {sellerNetProceeds.ToString("N2", CultureInfo.InvariantCulture)} {currencyCode}.",
                    saleArgs)
                : new NotificationText("buildingSold", "Building sold", soldMessage, saleArgs),
            currentTick,
            buildingId: building.Id);

        // Notify buyer
        PlayerNotificationService.Add(
            db,
            offer.BuyerPlayerId,
            PlayerNotificationType.BuildingOfferAccepted,
            new NotificationText(
                "offerAccepted",
                "Offer accepted!",
                $"Your offer of {salePrice.ToString("N2", CultureInfo.InvariantCulture)} {currencyCode} for {building.Name} was accepted. Building transferred to {offer.BuyerCompany.Name}.",
                new { price = decimal.Round(salePrice, 2), currency = currencyCode, building = building.Name, buyer = offer.BuyerCompany.Name }),
            currentTick,
            buildingId: building.Id);
    }
}
