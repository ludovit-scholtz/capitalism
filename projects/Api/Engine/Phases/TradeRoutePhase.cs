using Api.Data.Entities;
using Api.Engine;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine.Phases;

/// <summary>
/// Processes inter-city trade routes each tick.
/// Routes start in IN_TRANSIT state (inventory is deducted at creation time via mutation).
/// This phase handles delivery: when a route's ExpectedArrivalTick is reached,
/// it tries to push the inventory into the destination purchase unit.
/// If the unit has space the route is DELIVERED (payment settled, shipping cost deducted).
/// If the unit is full the route is FAILED and inventory is returned to the source building.
/// </summary>
public sealed class TradeRoutePhase : ITickPhase
{
    public string Name => "TradeRoutes";

    /// <summary>
    /// Runs after purchasing (600) so that local purchases don't pre-fill destination
    /// units before an arriving inter-city delivery is evaluated.
    /// </summary>
    public int Order => 650;

    public async Task ProcessAsync(TickContext context)
    {
        // Load all in-transit routes whose arrival tick has been reached.
        var arrivingRoutes = context.Db.InterCityTradeRoutes
            .Where(r => r.Status == TradeRouteStatus.InTransit
                        && r.ExpectedArrivalTick <= context.CurrentTick)
            .ToList();

        foreach (var route in arrivingRoutes)
        {
            await ProcessArrivalAsync(context, route);
        }
    }

    /// <summary>
    /// Where the seller is paid: never a deposit, since the bank would not receive the cash, and never another company's
    /// account, which the source building can still point at once it has been sold.
    /// </summary>
    private static BankAccount? GetPayeeAccount(TickContext context, Building sourceBuilding, Guid sellerCompanyId)
    {
        var currency = CurrencyOf(context, sourceBuilding);
        var assigned = context.GetBuildingFundingAccount(sourceBuilding);
        if (assigned?.CompanyId == sellerCompanyId && !assigned.IsBankDeposit && assigned.CurrencyCode == currency)
            return assigned;

        var accounts = context.GetCompanyBankAccounts(sellerCompanyId).Where(account => !account.IsBankDeposit);
        return CompanyBankingService.FindPreferredAccount(accounts, currency);
    }

    private static async Task EnsurePayeeAccountAsync(TickContext context, InterCityTradeRoute route)
    {
        if (await FindSourceAsync(context, route) is not { } sourceBuilding
            || !context.CompaniesById.ContainsKey(route.CompanyId)
            || GetPayeeAccount(context, sourceBuilding, route.CompanyId) is not null)
        {
            return;
        }

        var currency = CurrencyOf(context, sourceBuilding);
        var account = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(context.Db, route.CompanyId, currency);
        context.BankAccountsById.TryAdd(account.Id, account);
    }

    /// <summary>Goods that left a building before it was demolished still arrive and are still paid for.</summary>
    private static async Task<Building?> FindSourceAsync(TickContext context, InterCityTradeRoute route)
        => context.BuildingsById.GetValueOrDefault(route.SourceBuildingId)
            ?? await context.Db.Buildings.FirstOrDefaultAsync(building => building.Id == route.SourceBuildingId);

    private static string CurrencyOf(TickContext context, Building building)
        => context.CitiesById.GetValueOrDefault(building.CityId)?.CurrencyCode ?? "EUR";

    /// <summary>The money a delivery can be paid from: never a deposit, since the bank's cash would not move with it.</summary>
    private static List<BankAccount> GetBuyerAccounts(TickContext context, Building destBuilding)
    {
        // A route's price is in the destination city's currency.
        var currency = CurrencyOf(context, destBuilding);
        return context.GetCompanyBankAccounts(destBuilding.CompanyId)
            .Where(account => account.CurrencyCode == currency && !account.IsBankDeposit)
            .ToList();
    }

    private static async Task ProcessArrivalAsync(TickContext context, InterCityTradeRoute route)
    {
        // Source building must exist.
        if (await FindSourceAsync(context, route) is not { } sourceBuilding)
        {
            FailRoute(context, route, "Source building not found.");
            return;
        }

        // Destination building must exist and not be suspended.
        if (!context.BuildingsById.TryGetValue(route.DestinationBuildingId, out var destBuilding)
            || destBuilding.DestroyedAtUtc is not null)
        {
            ReturnInventoryToSource(context, route, sourceBuilding);
            FailRoute(context, route, "Destination building not found.");
            return;
        }
        if (destBuilding.IsSuspendedForFunds)
        {
            ReturnInventoryToSource(context, route, sourceBuilding);
            FailRoute(context, route, "Destination building suspended for insufficient funds.");
            return;
        }

        // Destination purchase unit must exist and not be under upgrade.
        if (!context.UnitsByBuilding.TryGetValue(destBuilding.Id, out var destUnits))
        {
            ReturnInventoryToSource(context, route, sourceBuilding);
            FailRoute(context, route, "No units found in destination building.");
            return;
        }
        var destUnit = destUnits.FirstOrDefault(u => u.Id == route.DestinationBuildingUnitId);
        if (destUnit is null || context.UnitsUnderUpgrade.Contains(destUnit.Id))
        {
            ReturnInventoryToSource(context, route, sourceBuilding);
            FailRoute(context, route, "Destination unit unavailable or under upgrade.");
            return;
        }

        // The buyer's order may have changed, or the route may predate the need for one.
        if (!context.CompaniesById.TryGetValue(route.CompanyId, out var seller)
            || !context.CompaniesById.TryGetValue(destBuilding.CompanyId, out var buyer)
            || !TradeRouteHolds.Holds(route, destUnit, destBuilding, seller, buyer))
        {
            ReturnInventoryToSource(context, route, sourceBuilding);
            FailRoute(context, route, "The buyer no longer orders this item at this price.");
            return;
        }

        // Another company is not handed goods it cannot pay for.
        if (buyer.Id != seller.Id
            && CompanyBankingService.GetAvailableBalance(GetBuyerAccounts(context, destBuilding)) < route.Quantity * route.PricePerUnit)
        {
            ReturnInventoryToSource(context, route, sourceBuilding);
            FailRoute(context, route, "The buyer cannot pay for this delivery.");
            return;
        }

        // Check if destination unit has sufficient free space.
        // The arriving goods take the room held for them, so a purchasing unit is measured without the holds.
        var freeSpace = context.GetUnitPhysicalFreeSpace(destUnit);
        if (freeSpace < route.Quantity)
        {
            // Partial delivery not supported; return all goods to source.
            ReturnInventoryToSource(context, route, sourceBuilding);
            FailRoute(context, route, $"Destination unit full (free space={freeSpace:F2}, needed={route.Quantity:F2}).");
            return;
        }

        // Deliver inventory to destination unit.
        var destInventory = context.GetOrCreateUnitInventory(
            destBuilding.Id,
            destUnit.Id,
            route.ResourceTypeId,
            route.ProductTypeId);
        // Goods bought from another player cost the buyer what was paid. Between a player's own companies the price is free
        // to choose, even zero, so the goods keep their cost.
        context.AddInventory(
            destInventory, route.Quantity,
            buyer.PlayerId == seller.PlayerId ? route.SourcingCostTotal : route.Quantity * route.PricePerUnit,
            route.Quality);

        // Record inflow history on the destination unit.
        context.RecordUnitResourceHistory(
            destBuilding.Id, destUnit.Id,
            route.ResourceTypeId, route.ProductTypeId,
            inflowQuantity: route.Quantity);

        // Opened only now, so a refused route leaves no empty account behind.
        await EnsurePayeeAccountAsync(context, route);

        // Settle payment: debit buyer, credit seller.
        var totalRevenue = route.Quantity * route.PricePerUnit;
        SettlePayment(context, route, sourceBuilding, destBuilding, totalRevenue);

        // Mark delivered.
        route.Status = TradeRouteStatus.Delivered;
        route.CompletedAtUtc = DateTime.UtcNow;

        EmitDeliveryNotifications(context, route, sourceBuilding, destBuilding);
    }

    private static void ReturnInventoryToSource(TickContext context, InterCityTradeRoute route, Building sourceBuilding)
    {
        if (!context.UnitsByBuilding.TryGetValue(sourceBuilding.Id, out var sourceUnits))
            return;

        var sourceUnit = sourceUnits.FirstOrDefault(u => u.Id == route.SourceBuildingUnitId);
        if (sourceUnit is null)
            return;

        var sourceInventory = context.GetOrCreateUnitInventory(
            sourceBuilding.Id,
            sourceUnit.Id,
            route.ResourceTypeId,
            route.ProductTypeId);
        context.AddInventory(sourceInventory, route.Quantity, route.SourcingCostTotal, route.Quality);

        context.RecordUnitResourceHistory(
            sourceBuilding.Id, sourceUnit.Id,
            route.ResourceTypeId, route.ProductTypeId,
            inflowQuantity: route.Quantity);
    }

    private static void SettlePayment(
        TickContext context,
        InterCityTradeRoute route,
        Building sourceBuilding,
        Building destBuilding,
        decimal totalRevenue)
    {
        if (!context.CompaniesById.TryGetValue(route.CompanyId, out var sellerCompany))
            return;

        // Get destination company for payment.
        if (!context.CompaniesById.TryGetValue(destBuilding.CompanyId, out var buyerCompany))
            return;

        // Only a route between buildings of one company can arrive unpaid: the goods are delivered and no money moves.
        var buyerAccounts = GetBuyerAccounts(context, destBuilding);
        var buyerFundingAccount = context.GetBuildingFundingAccount(destBuilding);
        if (buyerFundingAccount is not null && !buyerAccounts.Contains(buyerFundingAccount))
            buyerFundingAccount = null;
        IReadOnlyList<(Guid? AccountId, decimal Amount)> paidFrom = [];
        if (buyerFundingAccount is not null && buyerFundingAccount.Balance >= totalRevenue)
        {
            buyerFundingAccount.Balance -= totalRevenue;
            paidFrom = [(buyerFundingAccount.IdFor(buyerCompany.Id), totalRevenue)];
        }
        else if (CompanyBankingService.GetAvailableBalance(buyerAccounts) >= totalRevenue)
        {
            paidFrom = CompanyBankingService.DebitByAccount(buyerAccounts, totalRevenue, totalRevenue, null, null);
        }

        // The seller receives the equivalent in its own city's currency, only when the buyer was successfully debited.
        var sellerRevenue = TradeRouteTerms.SellerReceives(
            totalRevenue, CurrencyOf(context, destBuilding), CurrencyOf(context, sourceBuilding), context.EurFxRates);
        BankAccount? revenueAccount = null;
        if (paidFrom.Count > 0 && totalRevenue > 0m)
        {
            // There is one: ProcessArrivalAsync opened it when the company had none that could be paid into.
            revenueAccount = GetPayeeAccount(context, sourceBuilding, sellerCompany.Id);
            if (revenueAccount is not null)
                revenueAccount.Balance += sellerRevenue;
        }

        var sellerAccount2 = context.GetBuildingFundingAccount(sourceBuilding);
        if (sellerAccount2?.CompanyId != sellerCompany.Id || sellerAccount2.IsBankDeposit)
            sellerAccount2 = null;

        // Calculate and deduct actual shipping cost from seller.
        var itemWeight = ComputeItemWeight(context, route.ResourceTypeId, route.ProductTypeId);
        var destCity = context.CitiesById.GetValueOrDefault(destBuilding.CityId);
        var fuelIndex = destCity?.FuelPriceIndex ?? 1.0m;
        var shippingCostPerUnit = GlobalExchangeCalculator.ComputeTransitCostPerUnit(
            sourceBuilding.Latitude, sourceBuilding.Longitude,
            destBuilding.Latitude, destBuilding.Longitude,
            itemWeight, fuelIndex);
        var actualShippingCost = shippingCostPerUnit * route.Quantity * context.GlobalEventTradeRouteMultiplier;

        route.ShippingCostActual = actualShippingCost;

        // Deduct shipping cost from seller, clamped to available funds so the ledger
        // never records a charge the seller could not actually pay (phantom ledger).
        var shippingCostPaid = 0m;
        IReadOnlyList<(Guid? AccountId, decimal Amount)> shippingPaidFrom = [];
        if (actualShippingCost > 0m)
        {
            if (sellerAccount2 is not null && sellerAccount2.Balance >= actualShippingCost)
            {
                sellerAccount2.Balance -= actualShippingCost;
                shippingCostPaid = actualShippingCost;
                shippingPaidFrom = [(sellerAccount2.IdFor(sellerCompany.Id), shippingCostPaid)];
            }
            else
            {
                var sellerAccounts = context.GetCompanyBankAccounts(sellerCompany.Id).Where(account => !account.IsBankDeposit).ToList();
                shippingCostPaid = Math.Max(0m, Math.Min(CompanyBankingService.GetAvailableBalance(sellerAccounts), actualShippingCost));
                if (shippingCostPaid > 0m)
                {
                    shippingPaidFrom = CompanyBankingService.DebitByAccount(sellerAccounts, shippingCostPaid, shippingCostPaid, null, null);
                }
            }
        }

        // Ledger: buyer purchasing cost.
        foreach (var share in paidFrom.Where(_ => totalRevenue > 0m))
        {
            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = buyerCompany.Id,
                BuildingId = destBuilding.Id,
                BankAccountId = share.AccountId,
                Category = LedgerCategory.PurchasingCost,
                Description = $"Inter-city trade route delivery from {sellerCompany.Name}",
                Amount = -share.Amount,
                RecordedAtTick = context.CurrentTick,
                RecordedAtUtc = DateTime.UtcNow,
                ProductTypeId = route.ProductTypeId,
                ResourceTypeId = route.ResourceTypeId,
            });

        }

        // Ledger: seller revenue.
        if (paidFrom.Count > 0 && totalRevenue > 0m)
        {
            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = sellerCompany.Id,
                BuildingId = route.SourceBuildingId,
                BankAccountId = revenueAccount?.Id,
                Category = LedgerCategory.Revenue,
                Description = sellerCompany.Id == buyerCompany.Id
                    ? $"{LedgerEntry.InternalSalePrefix}trade route to {buyerCompany.Name}"
                    : $"Inter-city trade route sale to {buyerCompany.Name}",
                Amount = sellerRevenue,
                RecordedAtTick = context.CurrentTick,
                RecordedAtUtc = DateTime.UtcNow,
                ProductTypeId = route.ProductTypeId,
                ResourceTypeId = route.ResourceTypeId,
            });
        }

        // Ledger: seller shipping cost.
        foreach (var share in shippingPaidFrom)
        {
            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = sellerCompany.Id,
                BuildingId = route.SourceBuildingId,
                BankAccountId = share.AccountId,
                Category = LedgerCategory.ShippingCost,
                Description = $"Inter-city shipping cost to {destBuilding.Name ?? destCity?.Name ?? "destination"}",
                Amount = -share.Amount,
                RecordedAtTick = context.CurrentTick,
                RecordedAtUtc = DateTime.UtcNow,
            });
        }
    }

    private static void FailRoute(TickContext context, InterCityTradeRoute route, string reason)
    {
        route.Status = TradeRouteStatus.Failed;
        route.FailureReason = reason;
        route.CompletedAtUtc = DateTime.UtcNow;
    }

    private static void EmitDeliveryNotifications(
        TickContext context,
        InterCityTradeRoute route,
        Building sourceBuilding,
        Building destBuilding)
    {
        if (!context.CompaniesById.TryGetValue(route.CompanyId, out var sellerCompany))
            return;

        var itemName = route.ResourceTypeId.HasValue && context.ResourceTypesById.TryGetValue(route.ResourceTypeId.Value, out var resource)
            ? resource.Name
            : (route.ProductTypeId.HasValue && context.ProductTypesById.TryGetValue(route.ProductTypeId.Value, out var product)
                ? product.Name
                : "item");

        var shipmentMessage = $"Shipment arrived at {destBuilding.Name}: {route.Quantity:0.####} {itemName} from {sourceBuilding.Name}.";
        PlayerNotificationService.Add(
            context.Db,
            sellerCompany.PlayerId,
            PlayerNotificationType.ShipmentArrived,
            new NotificationText(
                "shipmentSent",
                "Shipment arrived",
                shipmentMessage,
                new { destination = destBuilding.Name, quantity = decimal.Round(route.Quantity, 4), item = NotificationArgs.Item(context.ResourceTypesById, context.ProductTypesById, route.ResourceTypeId, route.ProductTypeId, itemName), source = sourceBuilding.Name }),
            context.CurrentTick,
            sellerCompany.Id,
            destBuilding.Id,
            route.DestinationBuildingUnitId,
            bankAccountId: destBuilding.BankAccountId);

        if (context.CompaniesById.TryGetValue(destBuilding.CompanyId, out var buyerCompany)
            && buyerCompany.PlayerId != sellerCompany.PlayerId)
        {
            PlayerNotificationService.Add(
                context.Db,
                buyerCompany.PlayerId,
                PlayerNotificationType.ShipmentArrived,
                new NotificationText(
                    "shipmentDelivered",
                    "Shipment arrived",
                    $"{sellerCompany.Name} delivered {route.Quantity:0.####} {itemName} to {destBuilding.Name}.",
                    new { seller = sellerCompany.Name, quantity = decimal.Round(route.Quantity, 4), item = NotificationArgs.Item(context.ResourceTypesById, context.ProductTypesById, route.ResourceTypeId, route.ProductTypeId, itemName), destination = destBuilding.Name }),
                context.CurrentTick,
                buyerCompany.Id,
                destBuilding.Id,
                route.DestinationBuildingUnitId,
                bankAccountId: destBuilding.BankAccountId);
        }

        if (route.Quantity <= 0m || route.PricePerUnit <= 0m || route.ShippingCostActual <= 0m)
            return;

        var shippingCostPerUnit = route.ShippingCostActual / route.Quantity;
        // The shipping figure is not converted and is normally paid in the source city's currency, so the price is compared in that.
        var priceAtSource = FxRateHelper.ConvertAmount(
            route.PricePerUnit, CurrencyOf(context, destBuilding), CurrencyOf(context, sourceBuilding), context.EurFxRates);
        var shippingCostShare = shippingCostPerUnit / priceAtSource;
        const decimal marginErosionThreshold = 0.15m;
        if (shippingCostShare <= marginErosionThreshold)
            return;

        PlayerNotificationService.Add(
            context.Db,
            sellerCompany.PlayerId,
            PlayerNotificationType.LogisticsMarginErosion,
            new NotificationText(
                "logisticsCost",
                "Logistics cost warning",
                $"Shipping cost reached {(shippingCostShare * 100m):0.#}% of sale price on shipment to {destBuilding.Name}.",
                new { percent = decimal.Round(shippingCostShare * 100m, 1), destination = destBuilding.Name }),
            context.CurrentTick,
            sellerCompany.Id,
            sourceBuilding.Id,
            route.SourceBuildingUnitId,
            bankAccountId: sourceBuilding.BankAccountId);
    }

    private static decimal ComputeItemWeight(
        TickContext context,
        Guid? resourceTypeId,
        Guid? productTypeId)
        => GlobalExchangeCalculator.ComputeItemWeightPerUnit(
            resourceTypeId,
            productTypeId,
            context.ResourceTypesById,
            context.ProductTypesById,
            context.RecipesByProduct);

    /// <summary>
    /// Computes the number of ticks for a cross-city shipment.
    /// Based on road distance: 1 tick per 200 km, minimum 1.
    /// </summary>
    public static long ComputeTransitTicks(double distanceKm)
        => Math.Max(1L, (long)Math.Round(distanceKm / 200.0));
}
