using Api.Data;
using Api.Data.Entities;
using Api.Security;
using Api.Utilities;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>Floor for the early-cancellation fee rate so a contract written with a 0% penalty cannot be exited for free.</summary>
    internal const decimal MinEarlyCancellationFeePercent = 5m;

    [Authorize]
    public async Task<SupplyContractActionResult> ProposeSupplyContract(
        ProposeSupplyContractInput input,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization,
        CancellationToken cancellationToken)
    {
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var sellerCompany = await db.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(company => company.Id == input.SellerCompanyId, cancellationToken);
        if (sellerCompany is null || sellerCompany.PlayerId != userId)
        {
            throw objectAuthorization.Deny(
                userId,
                "company",
                input.SellerCompanyId,
                sellerCompany is null ? ObjectAuthorizationService.NotFoundReason : ObjectAuthorizationService.NotOwnedReason);
        }

        var buyerCompany = await db.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(company => company.Id == input.BuyerCompanyId, cancellationToken)
            ?? throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Buyer company was not found.")
                    .SetCode("BUYER_NOT_FOUND")
                    .Build());

        var sourceUnit = await db.BuildingUnits
            .Include(unit => unit.Building)
            .FirstOrDefaultAsync(unit =>
                unit.Id == input.SellerBuildingUnitId
                && unit.Building.CompanyId == input.SellerCompanyId
                && unit.Building.DestroyedAtUtc == null
                && unit.UnitType == UnitType.B2BSales,
                cancellationToken)
            ?? throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Seller must select a B2B sales unit owned by the seller company.")
                    .SetCode("INVALID_SELLER_UNIT")
                    .Build());

        if ((input.ResourceTypeId.HasValue && input.ProductTypeId.HasValue) || (!input.ResourceTypeId.HasValue && !input.ProductTypeId.HasValue))
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Contract must target either one resource or one product.")
                    .SetCode("INVALID_CONTRACT_ITEM")
                    .Build());
        }

        var quantityPerTick = decimal.Round(input.QuantityPerTick, 4, MidpointRounding.AwayFromZero);
        var pricePerUnit = decimal.Round(input.PricePerUnit, 4, MidpointRounding.AwayFromZero);
        if (quantityPerTick <= 0m || pricePerUnit <= 0m)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Quantity per tick and price per unit must be greater than zero.")
                    .SetCode("INVALID_CONTRACT_VALUES")
                    .Build());
        }

        var durationTicks = Math.Clamp(input.DurationTicks, 25, 500);
        var penaltyRate = Math.Clamp(input.PenaltyRatePercent, 0m, 100m);
        var currentTick = await GetCurrentTickAsync(db);
        var currencyCode = sourceUnit.Building.CityId != Guid.Empty
            ? await db.Cities.Where(city => city.Id == sourceUnit.Building.CityId).Select(city => city.CurrencyCode).FirstAsync(cancellationToken)
            : "EUR";

        var contract = new SupplyContract
        {
            Id = Guid.NewGuid(),
            SellerCompanyId = sellerCompany.Id,
            BuyerCompanyId = buyerCompany.Id,
            SellerBuildingUnitId = sourceUnit.Id,
            ResourceTypeId = input.ResourceTypeId,
            ProductTypeId = input.ProductTypeId,
            QuantityPerTick = quantityPerTick,
            PricePerUnit = pricePerUnit,
            DurationTicks = durationTicks,
            RemainingTicks = durationTicks,
            StartTick = currentTick + 1,
            PenaltyRatePercent = penaltyRate,
            CurrencyCode = currencyCode,
            Status = SupplyContractStatus.Pending,
            CreatedAtTick = currentTick,
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.SupplyContracts.Add(contract);

        PlayerNotificationService.Add(
            db,
            buyerCompany.PlayerId,
            PlayerNotificationType.SupplyContractProposed,
            new NotificationText(
                "supplyProposed",
                "Supply contract proposed",
                $"{sellerCompany.Name} proposed a long-term supply contract.",
                new { seller = sellerCompany.Name }),
            currentTick,
            buyerCompany.Id,
            relatedEntityType: "SUPPLY_CONTRACT",
            relatedEntityId: contract.Id);

        await SaveContractChangesAsync(db, cancellationToken);

        var populated = await LoadSupplyContractAsync(db, contract.Id, cancellationToken);
        return new SupplyContractActionResult
        {
            Success = true,
            Message = "Contract offer created.",
            Contract = Query.MapSupplyContractCard(populated),
        };
    }

    [Authorize]
    public async Task<SupplyContractActionResult> CounterProposeSupplyContract(
        Guid id,
        CounterProposeSupplyContractInput input,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization,
        CancellationToken cancellationToken)
    {
        // Waits for a running tick or sale, which may be ending this contract: a change under them would fail their save.
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(cancellationToken);
        var contract = await EnsurePendingCounterpartyContractAsync(id, db, httpContextAccessor, objectAuthorization, cancellationToken);
        EnsureTermsSeen(contract, input.TermsRevision);

        if (input.QuantityPerTick.HasValue)
        {
            var value = decimal.Round(input.QuantityPerTick.Value, 4, MidpointRounding.AwayFromZero);
            if (value <= 0m)
            {
                throw new GraphQLException(ErrorBuilder.New().SetMessage("Quantity must be greater than zero.").SetCode("INVALID_CONTRACT_VALUES").Build());
            }

            contract.QuantityPerTick = value;
        }

        if (input.PricePerUnit.HasValue)
        {
            var value = decimal.Round(input.PricePerUnit.Value, 4, MidpointRounding.AwayFromZero);
            if (value <= 0m)
            {
                throw new GraphQLException(ErrorBuilder.New().SetMessage("Price must be greater than zero.").SetCode("INVALID_CONTRACT_VALUES").Build());
            }

            contract.PricePerUnit = value;
        }

        if (input.DurationTicks.HasValue)
        {
            contract.DurationTicks = Math.Clamp(input.DurationTicks.Value, 25, 500);
            contract.RemainingTicks = contract.DurationTicks;
        }

        if (input.PenaltyRatePercent.HasValue)
        {
            contract.PenaltyRatePercent = Math.Clamp(input.PenaltyRatePercent.Value, 0m, 100m);
        }

        var currentTick = await GetCurrentTickAsync(db);
        contract.CreatedAtTick = currentTick;
        contract.CreatedAtUtc = DateTime.UtcNow;

        var sellerPlayerId = await db.Companies.Where(company => company.Id == contract.SellerCompanyId).Select(company => company.PlayerId).FirstAsync(cancellationToken);
        var buyerPlayerId = await db.Companies.Where(company => company.Id == contract.BuyerCompanyId).Select(company => company.PlayerId).FirstAsync(cancellationToken);
        var actorId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var targetPlayer = actorId == sellerPlayerId ? buyerPlayerId : sellerPlayerId;
        contract.AwaitingSellerApproval = actorId != sellerPlayerId;
        contract.TermsRevision++;
        PlayerNotificationService.Add(
            db,
            targetPlayer,
            PlayerNotificationType.SupplyContractProposed,
            new NotificationText(
                "supplyCounter",
                "Supply contract counter proposal",
                "A counter proposal was submitted for your supply contract."),
            currentTick,
            relatedEntityType: "SUPPLY_CONTRACT",
            relatedEntityId: contract.Id);

        await SaveContractChangesAsync(db, cancellationToken);
        var populated = await LoadSupplyContractAsync(db, contract.Id, cancellationToken);
        return new SupplyContractActionResult
        {
            Success = true,
            Message = "Counter proposal submitted.",
            Contract = Query.MapSupplyContractCard(populated),
        };
    }

    /// <summary>A revision left out stands for the original offer: a counter proposal is only answered by someone who has seen it.</summary>
    private static void EnsureTermsSeen(SupplyContract contract, int? termsRevision)
    {
        if ((termsRevision ?? 0) != contract.TermsRevision)
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("The terms have changed. Reload the offer before answering it.").SetCode("SUPPLY_CONTRACT_TERMS_CHANGED").Build());
        }
    }

    [Authorize]
    public async Task<SupplyContractActionResult> AcceptSupplyContract(
        Guid id,
        int? termsRevision,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization,
        CancellationToken cancellationToken)
    {
        // Waits for a running tick or sale, which may be ending this contract: a change under them would fail their save.
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(cancellationToken);
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var contract = await db.SupplyContracts
            .FirstOrDefaultAsync(item => item.Id == id, cancellationToken)
            ?? throw objectAuthorization.Deny(userId, "supply_contract", id, ObjectAuthorizationService.NotFoundReason);

        // The side that did not make the last proposal accepts it.
        var approverCompanyId = contract.AwaitingSellerApproval ? contract.SellerCompanyId : contract.BuyerCompanyId;
        var approverCompany = await db.Companies
            .AsNoTracking()
            .FirstOrDefaultAsync(company => company.Id == approverCompanyId, cancellationToken);
        if (approverCompany is null || approverCompany.PlayerId != userId)
        {
            var proposerId = contract.AwaitingSellerApproval ? contract.BuyerCompanyId : contract.SellerCompanyId;
            if (contract.Status == SupplyContractStatus.Pending
                && await db.Companies.AnyAsync(company => company.Id == proposerId && company.PlayerId == userId, cancellationToken))
            {
                throw new GraphQLException(ErrorBuilder.New().SetMessage("Your proposal is waiting for the other side to accept it.").SetCode("SUPPLY_CONTRACT_AWAITING_OTHER_SIDE").Build());
            }

            throw objectAuthorization.Deny(
                userId,
                "company",
                approverCompanyId,
                approverCompany is null ? ObjectAuthorizationService.NotFoundReason : ObjectAuthorizationService.NotOwnedReason);
        }

        if (contract.Status != SupplyContractStatus.Pending)
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Only pending contracts can be accepted.").SetCode("SUPPLY_CONTRACT_NOT_PENDING").Build());
        }

        EnsureTermsSeen(contract, termsRevision);

        var hasPurchaseUnit = await db.BuildingUnits
            .Include(unit => unit.Building)
            .AnyAsync(unit =>
                unit.Building.CompanyId == contract.BuyerCompanyId && unit.Building.DestroyedAtUtc == null
                && unit.UnitType == UnitType.Purchase
                && (contract.ResourceTypeId.HasValue ? unit.ResourceTypeId == contract.ResourceTypeId : unit.ProductTypeId == contract.ProductTypeId),
                cancellationToken);

        if (!hasPurchaseUnit)
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Buyer company must have a matching purchase unit before accepting.").SetCode("MISSING_PURCHASE_UNIT").Build());
        }

        // The offer can outlive the unit it ships from, which its owner may have removed, rebuilt or sold since.
        var sourceStands = await db.BuildingUnits.AnyAsync(
            unit => unit.Id == contract.SellerBuildingUnitId
                && unit.UnitType == UnitType.B2BSales
                && unit.Building.CompanyId == contract.SellerCompanyId
                && unit.Building.DestroyedAtUtc == null,
            cancellationToken);
        if (!sourceStands)
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("The seller no longer has the sales unit this contract ships from.").SetCode("SUPPLY_CONTRACT_SOURCE_GONE").Build());
        }

        var currentTick = await GetCurrentTickAsync(db);
        contract.Status = SupplyContractStatus.Active;
        contract.ActivatedAtTick = currentTick;
        contract.ActivatedAtUtc = DateTime.UtcNow;
        contract.StartTick = currentTick + 1;

        var proposerCompanyId = contract.AwaitingSellerApproval ? contract.BuyerCompanyId : contract.SellerCompanyId;
        var proposerCompany = await db.Companies.AsNoTracking().FirstAsync(company => company.Id == proposerCompanyId, cancellationToken);
        PlayerNotificationService.Add(
            db,
            proposerCompany.PlayerId,
            PlayerNotificationType.SupplyContractAccepted,
            new NotificationText(
                "supplyAccepted",
                "Supply contract accepted",
                $"{approverCompany.Name} accepted your supply contract.",
                new { company = approverCompany.Name }),
            currentTick,
            proposerCompanyId,
            relatedEntityType: "SUPPLY_CONTRACT",
            relatedEntityId: contract.Id);

        await SaveContractChangesAsync(db, cancellationToken);
        var populated = await LoadSupplyContractAsync(db, contract.Id, cancellationToken);
        return new SupplyContractActionResult
        {
            Success = true,
            Message = "Contract accepted.",
            Contract = Query.MapSupplyContractCard(populated),
        };
    }

    [Authorize]
    public async Task<SupplyContractActionResult> RejectSupplyContract(
        Guid id,
        int? termsRevision,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization,
        CancellationToken cancellationToken)
    {
        // Waits for a running tick or sale, which may be ending this contract: a change under them would fail their save.
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(cancellationToken);
        var contract = await EnsurePendingCounterpartyContractAsync(id, db, httpContextAccessor, objectAuthorization, cancellationToken);
        // Refusing terms one has not seen would throw away a counter offer unread.
        EnsureTermsSeen(contract, termsRevision);
        var currentTick = await GetCurrentTickAsync(db);
        contract.Status = SupplyContractStatus.Cancelled;
        contract.CancelledAtTick = currentTick;
        contract.CancelledAtUtc = DateTime.UtcNow;

        var sellerCompany = await db.Companies.AsNoTracking().FirstAsync(company => company.Id == contract.SellerCompanyId, cancellationToken);
        var buyerCompany = await db.Companies.AsNoTracking().FirstAsync(company => company.Id == contract.BuyerCompanyId, cancellationToken);
        var actorId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var targetPlayerId = actorId == sellerCompany.PlayerId ? buyerCompany.PlayerId : sellerCompany.PlayerId;

        PlayerNotificationService.Add(
            db,
            targetPlayerId,
            PlayerNotificationType.SupplyContractRejected,
            new NotificationText(
                "supplyRejected",
                "Supply contract rejected",
                "A supply contract offer was rejected."),
            currentTick,
            relatedEntityType: "SUPPLY_CONTRACT",
            relatedEntityId: contract.Id);

        await SaveContractChangesAsync(db, cancellationToken);
        var populated = await LoadSupplyContractAsync(db, contract.Id, cancellationToken);
        return new SupplyContractActionResult
        {
            Success = true,
            Message = "Contract rejected.",
            Contract = Query.MapSupplyContractCard(populated),
        };
    }
}
