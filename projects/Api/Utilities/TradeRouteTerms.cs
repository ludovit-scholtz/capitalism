using Api.Data.Entities;

namespace Api.Utilities;

/// <summary>What a trade route may charge, and whom: delivery debits the destination's owner without asking again.</summary>
public static class TradeRouteTerms
{
    /// <summary>
    /// The price is in the destination's currency. A seller in another currency receives it converted less the forex fee, so
    /// that a route is no cheaper way to exchange money than the forex market.
    /// </summary>
    public static decimal SellerReceives(
        decimal amount, string priceCurrency, string sellerCurrency, IReadOnlyDictionary<string, decimal> eurRates)
        => priceCurrency == sellerCurrency
            ? amount
            : Math.Round(FxRateHelper.ConvertAmount(amount * 0.99m, priceCurrency, sellerCurrency, eurRates), 4);

    /// <summary>
    /// A player may ship to their own buildings at any price of zero or more. Another player's company pays only for what
    /// it has asked for: its purchasing unit must be set to the item and name the seller as its locked vendor, with a maximum
    /// price at or above the route's price and a minimum quality the goods meet.
    /// </summary>
    public static bool BuyerAccepts(
        BuildingUnit destinationUnit,
        Guid sellerPlayerId,
        Guid sellerCompanyId,
        Guid buyerPlayerId,
        Guid? resourceTypeId,
        Guid? productTypeId,
        decimal pricePerUnit,
        decimal quality)
    {
        if (pricePerUnit < 0m)
        {
            return false;
        }

        return buyerPlayerId == sellerPlayerId
            || (destinationUnit.UnitType == UnitType.Purchase
                && destinationUnit.ResourceTypeId == resourceTypeId
                && destinationUnit.ProductTypeId == productTypeId
                && destinationUnit.MaxPrice >= pricePerUnit
                && quality >= (destinationUnit.MinQuality ?? 0m)
                && destinationUnit.VendorLockCompanyId == sellerCompanyId);
    }
}
