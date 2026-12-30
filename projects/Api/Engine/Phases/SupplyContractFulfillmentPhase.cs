using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine.Phases;

/// <summary>
/// Executes active long-term supply contracts after mining and before manufacturing.
/// </summary>
public sealed class SupplyContractFulfillmentPhase : ITickPhase
{
    public string Name => "SupplyContractFulfillment";
    public int Order => 620;

    public async Task ProcessAsync(TickContext context)
    {
        var activeContracts = await context.Db.SupplyContracts
            .Where(contract =>
                contract.Status == SupplyContractStatus.Active
                && contract.StartTick <= context.CurrentTick
                && contract.RemainingTicks > 0)
            // The oldest is paid first when a buyer cannot pay them all.
            .OrderBy(contract => contract.StartTick).ThenBy(contract => contract.Id)
            .ToListAsync();

        // Read once: waiting contracts pile up, and each would otherwise ask on every tick.
        var toldSince = context.CurrentTick - WaitingReminderTicks;
        var toldLately = activeContracts.Count == 0
            ? []
            : (await context.Db.PlayerNotifications.AsNoTracking()
                    .Where(notification => notification.Type == PlayerNotificationType.SupplyContractWaiting
                        && notification.CreatedAtTick > toldSince)
                    .Select(notification => new { notification.RelatedEntityId, notification.PlayerId })
                    .ToListAsync())
                .Select(notification => (notification.RelatedEntityId, notification.PlayerId))
                .ToHashSet();

        // An earlier phase can have ended one without it being saved yet.
        foreach (var contract in activeContracts.Where(contract => contract.Status == SupplyContractStatus.Active))
        {
            await ProcessContractAsync(context, contract, toldLately);
        }
    }

    private static async Task ProcessContractAsync(TickContext context, SupplyContract contract, HashSet<(Guid?, Guid)> toldLately)
    {
        if (!context.CompaniesById.TryGetValue(contract.SellerCompanyId, out var sellerCompany)
            || !context.CompaniesById.TryGetValue(contract.BuyerCompanyId, out var buyerCompany))
        {
            contract.Status = SupplyContractStatus.Breached;
            return;
        }

        // Demolishing or losing the building ends the contract, without a penalty.
        if (await IsSourceDemolishedAsync(context, contract))
        {
            EndForDemolishedSource(context, contract, sellerCompany, buyerCompany);
            return;
        }

        // A sale ends the building's contracts; one that outlived a sale ends here, with nothing shipped and no penalty.
        if (IsSourceSold(context, contract))
        {
            contract.Status = SupplyContractStatus.Cancelled;
            contract.CancelledAtTick = context.CurrentTick;
            contract.CancelledAtUtc = DateTime.UtcNow;
            return;
        }

        // A delivery happens only when the buyer can pay all of it from current accounts in the contract's currency. An
        // unpaid tick ships nothing, costs nobody a penalty and does not count down, so having no money is no way out.
        var buyerAccounts = CurrentAccounts(context, buyerCompany.Id, contract.CurrencyCode);
        var cost = decimal.Round(contract.QuantityPerTick * contract.PricePerUnit, 4, MidpointRounding.AwayFromZero);
        if (cost > 0m && CompanyBankingService.GetAvailableBalance(buyerAccounts) < cost)
        {
            NotifyWaiting(context, contract, sellerCompany, buyerCompany, toldLately,
                new NotificationText(
                    "contractWaitingFunds",
                    "Supply contract waiting",
                    $"{buyerCompany.Name} cannot pay a full delivery from {sellerCompany.Name} in {contract.CurrencyCode}.{WaitingSuffix}",
                    new { buyer = buyerCompany.Name, seller = sellerCompany.Name, currency = contract.CurrencyCode }));
            return;
        }

        if (!TryResolveSource(context, contract, out var sourceBuilding, out var sourceUnit, out var sourceInventory))
        {
            await ApplyUnderdeliveryAsync(context, contract, sellerCompany, buyerCompany, contract.QuantityPerTick, "Source B2B unit or inventory unavailable.");
            FinalizeTick(contract, context.CurrentTick);
            return;
        }

        // Without a purchasing unit the buyer cannot take delivery: wait as for money, rather than penalise the seller.
        var buyerPurchaseUnit = ResolveBuyerPurchaseUnit(context, buyerCompany.Id, contract);
        if (buyerPurchaseUnit is null || !context.BuildingsById.TryGetValue(buyerPurchaseUnit.BuildingId, out var buyerBuilding))
        {
            NotifyWaiting(context, contract, sellerCompany, buyerCompany, toldLately,
                new NotificationText(
                    "contractWaitingUnit",
                    "Supply contract waiting",
                    $"{buyerCompany.Name} has no purchasing unit for the delivery from {sellerCompany.Name}.{WaitingSuffix}",
                    new { buyer = buyerCompany.Name, seller = sellerCompany.Name }));
            return;
        }

        // A signed contract is not kept out by room held for trade routes: it carries penalties and a countdown.
        var receivingSpace = context.GetUnitPhysicalFreeSpace(buyerPurchaseUnit);
        var deliveredQuantity = Math.Min(contract.QuantityPerTick, Math.Min(sourceInventory.Quantity, receivingSpace));

        decimal withdrawnCost = 0m;
        if (deliveredQuantity > 0m)
        {
            var withdrawn = context.WithdrawInventory(sourceInventory, deliveredQuantity);
            deliveredQuantity = withdrawn.Quantity;
            withdrawnCost = withdrawn.SourcingCostTotal;

            var buyerInventory = context.GetOrCreateUnitInventory(
                buyerBuilding.Id,
                buyerPurchaseUnit.Id,
                contract.ResourceTypeId,
                contract.ProductTypeId);
            context.AddInventory(buyerInventory, deliveredQuantity, withdrawnCost, sourceInventory.Quality);
            context.RecordUnitResourceHistory(
                buyerBuilding.Id,
                buyerPurchaseUnit.Id,
                contract.ResourceTypeId,
                contract.ProductTypeId,
                inflowQuantity: deliveredQuantity);
        }

        if (deliveredQuantity > 0m)
        {
            if (CurrentAccounts(context, sellerCompany.Id, contract.CurrencyCode).Count == 0)
            {
                var opened = await BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(context.Db, sellerCompany.Id, contract.CurrencyCode);
                context.BankAccountsById.TryAdd(opened.Id, opened);
            }

            var settlement = Math.Min(cost, decimal.Round(deliveredQuantity * contract.PricePerUnit, 4, MidpointRounding.AwayFromZero));
            var paidFrom = CompanyBankingService.DebitByAccount(buyerAccounts, settlement, settlement, contract.CurrencyCode, null);
            CompanyBankingService.TryCredit(
                CurrentAccounts(context, sellerCompany.Id, contract.CurrencyCode), settlement, contract.CurrencyCode, out var sellerAccount);

            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = sellerCompany.Id,
                BuildingId = sourceBuilding.Id,
                BankAccountId = sellerAccount?.Id,
                Category = LedgerCategory.SupplyContractRevenue,
                Description = $"Supply contract delivery to {buyerCompany.Name}",
                Amount = settlement,
                RecordedAtTick = context.CurrentTick,
                RecordedAtUtc = DateTime.UtcNow,
                ResourceTypeId = contract.ResourceTypeId,
                ProductTypeId = contract.ProductTypeId,
            });
            foreach (var share in paidFrom)
            {
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = buyerCompany.Id,
                    BuildingId = buyerBuilding.Id,
                    BankAccountId = share.AccountId,
                    Category = LedgerCategory.SupplyContractPayment,
                    Description = $"Supply contract purchase from {sellerCompany.Name}",
                    Amount = -share.Amount,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                    ResourceTypeId = contract.ResourceTypeId,
                    ProductTypeId = contract.ProductTypeId,
                });
            }
        }

        contract.TotalDeliveredQuantity += deliveredQuantity;
        if (!contract.FirstDeliveryNotified && deliveredQuantity > 0m)
        {
            contract.FirstDeliveryNotified = true;
            PlayerNotificationService.Add(
                context.Db,
                sellerCompany.PlayerId,
                PlayerNotificationType.SupplyContractFirstDelivery,
                new NotificationText(
                    "firstDeliverySeller",
                    "First supply contract delivery completed",
                    $"{buyerCompany.Name} received the first scheduled shipment.",
                    new { buyer = buyerCompany.Name }),
                context.CurrentTick,
                sellerCompany.Id,
                relatedEntityType: "SUPPLY_CONTRACT",
                relatedEntityId: contract.Id);
            if (buyerCompany.PlayerId != sellerCompany.PlayerId)
            {
                PlayerNotificationService.Add(
                    context.Db,
                    buyerCompany.PlayerId,
                    PlayerNotificationType.SupplyContractFirstDelivery,
                    new NotificationText(
                        "firstDeliveryBuyer",
                        "First supply contract delivery completed",
                        $"{sellerCompany.Name} delivered the first scheduled shipment.",
                        new { seller = sellerCompany.Name }),
                    context.CurrentTick,
                    buyerCompany.Id,
                    relatedEntityType: "SUPPLY_CONTRACT",
                    relatedEntityId: contract.Id);
            }
        }

        var missed = decimal.Round(Math.Max(0m, contract.QuantityPerTick - deliveredQuantity), 4, MidpointRounding.AwayFromZero);
        if (missed > 0m)
        {
            await ApplyUnderdeliveryAsync(context, contract, sellerCompany, buyerCompany, missed, "Scheduled quantity was only partially delivered.");
        }

        FinalizeTick(contract, context.CurrentTick);
        if (contract.RemainingTicks == 0)
        {
            contract.Status = SupplyContractStatus.Fulfilled;
            contract.CompletedAtTick = context.CurrentTick;
            contract.CompletedAtUtc = DateTime.UtcNow;
            PlayerNotificationService.Add(context.Db, sellerCompany.PlayerId, PlayerNotificationType.SupplyContractFulfilled, new NotificationText("contractFulfilled", "Supply contract fulfilled", "A supply contract reached its final delivery tick."), context.CurrentTick, sellerCompany.Id, relatedEntityType: "SUPPLY_CONTRACT", relatedEntityId: contract.Id);
            if (sellerCompany.PlayerId != buyerCompany.PlayerId)
            {
                PlayerNotificationService.Add(context.Db, buyerCompany.PlayerId, PlayerNotificationType.SupplyContractFulfilled, new NotificationText("contractFulfilled", "Supply contract fulfilled", "A supply contract reached its final delivery tick."), context.CurrentTick, buyerCompany.Id, relatedEntityType: "SUPPLY_CONTRACT", relatedEntityId: contract.Id);
            }
        }
    }

    private static async Task ApplyUnderdeliveryAsync(TickContext context, SupplyContract contract, Company sellerCompany, Company buyerCompany, decimal missedQuantity, string reason)
    {
        contract.TotalUndeliveredQuantity += missedQuantity;
        var penalty = decimal.Round(missedQuantity * contract.PricePerUnit * (contract.PenaltyRatePercent / 100m), 4, MidpointRounding.AwayFromZero);
        if (penalty <= 0m)
        {
            return;
        }

        // Clamp the penalty to the seller's available balance and record only the amount
        // actually paid so an under-funded seller cannot credit the buyer with phantom cash.
        await context.CoverFromDepositsAsync(
            sellerCompany.Id, penalty - CompanyBankingService.GetOrdinaryBalance(context.GetCompanyBankAccounts(sellerCompany.Id)), contract.CurrencyCode);
        var availablePenaltyFunds = CompanyBankingService.GetAvailableBalance(context.GetCompanyBankAccounts(sellerCompany.Id));
        var penaltyPaid = Math.Min(availablePenaltyFunds, penalty);
        if (penaltyPaid <= 0m)
        {
            return;
        }

        var paidFrom = CompanyBankingService.DebitByAccount(
            context.GetCompanyBankAccounts(sellerCompany.Id), penaltyPaid, penaltyPaid, null, null);
        CompanyBankingService.TryCredit(context.GetCompanyBankAccounts(buyerCompany.Id), penaltyPaid, null, out var buyerAccount);
        contract.TotalPenaltyAmount += penaltyPaid;
        contract.PenaltyCount++;

        foreach (var share in paidFrom)
        {
            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = sellerCompany.Id,
                BankAccountId = share.AccountId,
                Category = LedgerCategory.SupplyContractPenalty,
                Description = $"Under-delivery penalty paid: {reason}",
                Amount = -share.Amount,
                RecordedAtTick = context.CurrentTick,
                RecordedAtUtc = DateTime.UtcNow,
                ResourceTypeId = contract.ResourceTypeId,
                ProductTypeId = contract.ProductTypeId,
            });
        }

        context.Db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(),
            CompanyId = buyerCompany.Id,
            BankAccountId = buyerAccount?.Id,
            Category = LedgerCategory.SupplyContractPenalty,
            Description = $"Under-delivery compensation received: {reason}",
            Amount = penaltyPaid,
            RecordedAtTick = context.CurrentTick,
            RecordedAtUtc = DateTime.UtcNow,
            ResourceTypeId = contract.ResourceTypeId,
            ProductTypeId = contract.ProductTypeId,
        });

        PlayerNotificationService.Add(
            context.Db,
            sellerCompany.PlayerId,
            PlayerNotificationType.SupplyContractPenalty,
            new NotificationText(
                "penaltyPaid",
                "Supply contract penalty applied",
                $"Penalty applied for under-delivery: {penaltyPaid:N2} {contract.CurrencyCode}.",
                new { amount = NotificationArgs.Money(penaltyPaid), currency = contract.CurrencyCode }),
            context.CurrentTick,
            sellerCompany.Id,
            relatedEntityType: "SUPPLY_CONTRACT",
            relatedEntityId: contract.Id);
        if (sellerCompany.PlayerId != buyerCompany.PlayerId)
        {
            PlayerNotificationService.Add(
                context.Db,
                buyerCompany.PlayerId,
                PlayerNotificationType.SupplyContractPenalty,
                new NotificationText(
                    "penaltyReceived",
                    "Supply contract penalty applied",
                    $"Penalty credit received: {penaltyPaid:N2} {contract.CurrencyCode}.",
                    new { amount = NotificationArgs.Money(penaltyPaid), currency = contract.CurrencyCode }),
                context.CurrentTick,
                buyerCompany.Id,
                relatedEntityType: "SUPPLY_CONTRACT",
                relatedEntityId: contract.Id);
        }
    }

    private static void FinalizeTick(SupplyContract contract, long currentTick)
    {
        contract.RemainingTicks = Math.Max(0, contract.RemainingTicks - 1);
        if (contract.RemainingTicks == 0 && contract.Status == SupplyContractStatus.Active)
        {
            contract.Status = SupplyContractStatus.Fulfilled;
        }

        contract.CompletedAtTick ??= contract.Status == SupplyContractStatus.Fulfilled ? currentTick : null;
        contract.CompletedAtUtc ??= contract.Status == SupplyContractStatus.Fulfilled ? DateTime.UtcNow : null;
    }

    private static List<BankAccount> CurrentAccounts(TickContext context, Guid companyId, string currencyCode)
        => context.GetCompanyBankAccounts(companyId)
            .Where(account => account.CurrencyCode == currencyCode && !account.IsBankDeposit)
            .ToList();

    private const long WaitingReminderTicks = 24;
    private const string WaitingSuffix = " Nothing ships and the contract does not count down until that changes.";

    /// <summary>Tells each side why nothing ships, at most once in <see cref="WaitingReminderTicks"/>.</summary>
    private static void NotifyWaiting(
        TickContext context, SupplyContract contract, Company sellerCompany, Company buyerCompany,
        HashSet<(Guid?, Guid)> toldLately, NotificationText text)
    {
        foreach (var company in new[] { sellerCompany, buyerCompany }.DistinctBy(company => company.PlayerId))
        {
            if (toldLately.Contains((contract.Id, company.PlayerId)))
            {
                continue;
            }

            PlayerNotificationService.Add(
                context.Db,
                company.PlayerId,
                PlayerNotificationType.SupplyContractWaiting,
                text,
                context.CurrentTick,
                company.Id,
                severity: PlayerNotificationSeverity.Warning,
                relatedEntityType: "SUPPLY_CONTRACT",
                relatedEntityId: contract.Id);
        }
    }

    /// <summary>A demolished building's units are not in the tick, so only a source that is missing is looked up.</summary>
    private static async Task<bool> IsSourceDemolishedAsync(TickContext context, SupplyContract contract)
        => !context.UnitsByBuilding.Values.SelectMany(units => units).Any(unit => unit.Id == contract.SellerBuildingUnitId)
        && await context.Db.BuildingUnits.AsNoTracking()
            .AnyAsync(unit => unit.Id == contract.SellerBuildingUnitId && unit.Building.DestroyedAtUtc != null);

    private static void EndForDemolishedSource(TickContext context, SupplyContract contract, Company seller, Company buyer)
    {
        contract.Status = SupplyContractStatus.Cancelled;
        contract.CancelledAtTick = context.CurrentTick;
        contract.CancelledAtUtc = DateTime.UtcNow;
        foreach (var company in new[] { seller, buyer }.DistinctBy(company => company.PlayerId))
        {
            PlayerNotificationService.Add(
                context.Db,
                company.PlayerId,
                PlayerNotificationType.SupplyContractEnded,
                new NotificationText(
                    "contractSourceGone",
                    "Supply contract ended",
                    $"The building that supplied {buyer.Name} from {seller.Name} no longer stands. The contract ended without a penalty.",
                    new { buyer = buyer.Name, seller = seller.Name }),
                context.CurrentTick,
                company.Id,
                severity: PlayerNotificationSeverity.Warning,
                relatedEntityType: "SUPPLY_CONTRACT",
                relatedEntityId: contract.Id);
        }
    }

    private static bool IsSourceSold(TickContext context, SupplyContract contract)
        => context.UnitsByBuilding.Values.SelectMany(units => units)
            .FirstOrDefault(unit => unit.Id == contract.SellerBuildingUnitId) is { } source
        && context.BuildingsById.TryGetValue(source.BuildingId, out var building)
        && building.CompanyId != contract.SellerCompanyId;

    private static bool TryResolveSource(TickContext context, SupplyContract contract, out Building sourceBuilding, out BuildingUnit sourceUnit, out Inventory sourceInventory)
    {
        sourceBuilding = null!;
        sourceUnit = null!;
        sourceInventory = null!;

        sourceUnit = context.UnitsByBuilding.Values.SelectMany(units => units).FirstOrDefault(unit => unit.Id == contract.SellerBuildingUnitId && unit.UnitType == UnitType.B2BSales)!;
        if (sourceUnit is null)
        {
            return false;
        }

        if (!context.BuildingsById.TryGetValue(sourceUnit.BuildingId, out var resolvedBuilding))
        {
            return false;
        }

        sourceBuilding = resolvedBuilding;
        sourceInventory = context.GetOrCreateUnitInventory(sourceBuilding.Id, sourceUnit.Id, contract.ResourceTypeId, contract.ProductTypeId);
        return true;
    }

    private static BuildingUnit? ResolveBuyerPurchaseUnit(TickContext context, Guid buyerCompanyId, SupplyContract contract)
    {
        var (resourceTypeId, productTypeId) = (contract.ResourceTypeId, contract.ProductTypeId);
        var matching = context.UnitsByBuilding.Values
            .SelectMany(units => units)
            .Where(unit => unit.UnitType == UnitType.Purchase
                && context.BuildingsById.TryGetValue(unit.BuildingId, out var building)
                && building.CompanyId == buyerCompanyId
                && building.DestroyedAtUtc == null
                && (resourceTypeId.HasValue ? unit.ResourceTypeId == resourceTypeId : unit.ProductTypeId == productTypeId))
            .ToList();

        // Several contracts for the same goods must not all queue at a full unit while another stands free.
        decimal Space(BuildingUnit unit) => context.GetUnitPhysicalFreeSpace(unit);
        return matching.FirstOrDefault(unit => Space(unit) >= contract.QuantityPerTick) ?? matching.MaxBy(Space);
    }
}
