using System.Globalization;
using Api.Data;
using Api.Data.Entities;
using Api.Security;
using Api.Utilities;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    /// <summary>
    /// Allows a buyer to submit a purchase offer on a building listed for sale.
    /// The buyer must own the target company and the company must have sufficient funds.
    /// The buyer cannot make an offer on their own building.
    /// API-key callers can submit offers only for buyer companies owned by the authenticated principal.
    /// </summary>
    [Authorize]
    public async Task<BuildingSaleOffer> MakeOfferOnBuilding(
        MakeOfferOnBuildingInput input,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization)
    {
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        // An offer must not slip in while a merger or account purge is settling the building's offers.
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(httpContextAccessor.HttpContext.RequestAborted);

        var building = await db.Buildings
            .Include(b => b.Company)
            .ThenInclude(c => c.Player)
            .Include(b => b.City)
            .FirstOrDefaultAsync(b => b.Id == input.BuildingId);

        if (building is null || !building.IsForSale || !building.AskingPrice.HasValue || building.DestroyedAtUtc is not null)
        {
            throw objectAuthorization.Deny(
                userId,
                "building",
                input.BuildingId,
                building is null ? ObjectAuthorizationService.NotFoundReason : ObjectAuthorizationService.NotAvailableReason);
        }

        if (building.Company.PlayerId == userId)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("You cannot make an offer on your own building.")
                    .SetCode("CANNOT_BUY_OWN_BUILDING")
                    .Build());
        }

        if (input.OfferedPrice <= 0m)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Offered price must be positive.")
                    .SetCode("INVALID_PRICE")
                    .Build());
        }

        var buyerCompany = await db.Companies
            .Include(c => c.BankAccounts)
            .FirstOrDefaultAsync(c => c.Id == input.BuyerCompanyId);

        if (buyerCompany is null || buyerCompany.PlayerId != userId)
        {
            throw objectAuthorization.Deny(
                userId,
                "company",
                input.BuyerCompanyId,
                buyerCompany is null ? ObjectAuthorizationService.NotFoundReason : ObjectAuthorizationService.NotOwnedReason);
        }

        var currencyCode = building.City.CurrencyCode;
        // Money in a bank deposit is lent to that bank and has to be withdrawn before it can be offered.
        var spendableAccounts = buyerCompany.BankAccounts.Where(account => !account.IsBankDeposit).ToList();
        var availableBalance = CompanyBankingService.GetCurrencyBalance(spendableAccounts, currencyCode);
        if (availableBalance < input.OfferedPrice)
        {
            // Say so when the money is there but lent to a bank.
            if (CompanyBankingService.GetCurrencyBalance(
                    buyerCompany.BankAccounts.Where(account => !account.IsBaseCapitalDeposit), currencyCode) >= input.OfferedPrice)
            {
                throw new GraphQLException(
                    ErrorBuilder.New()
                        .SetMessage("Your money is in a bank deposit. Withdraw it first, then make the offer.")
                        .SetCode("FUNDS_IN_DEPOSIT")
                        .Build());
            }

            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Insufficient funds.")
                    .SetCode("INSUFFICIENT_FUNDS")
                    .Build());
        }

        // Prevent duplicate pending offers from the same buyer on the same building
        var existingPendingOffer = await db.BuildingSaleOffers
            .AnyAsync(o => o.BuildingId == building.Id
                && o.BuyerCompanyId == buyerCompany.Id
                && o.Status == BuildingSaleOfferStatus.Pending);

        if (existingPendingOffer)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("You already have a pending offer on this building. Withdraw or wait for resolution before submitting a new offer.")
                    .SetCode("DUPLICATE_OFFER")
                    .Build());
        }

        var gameState = await db.GameStates.FirstOrDefaultDeterministicAsync();
        var escrowReserved = CompanyBankingService.TryDebit(
            spendableAccounts,
            input.OfferedPrice,
            currencyCode);
        if (!escrowReserved)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("Insufficient funds.")
                    .SetCode("INSUFFICIENT_FUNDS")
                    .Build());
        }

        var offer = new BuildingSaleOffer
        {
            Id = Guid.NewGuid(),
            OfferVersion = Guid.NewGuid(),
            BuildingId = building.Id,
            BuyerPlayerId = userId,
            BuyerCompanyId = buyerCompany.Id,
            OfferedPrice = input.OfferedPrice,
            EscrowAmount = input.OfferedPrice,
            EscrowCurrencyCode = currencyCode,
            NegotiationNote = input.NegotiationNote?.Trim(),
            Status = BuildingSaleOfferStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.BuildingSaleOffers.Add(offer);

        // Notify the seller
        var sellerPlayer = building.Company.Player;
        PlayerNotificationService.Add(
            db,
            sellerPlayer.Id,
            PlayerNotificationType.BuildingOfferReceived,
            new NotificationText(
                "offerReceived",
                "New offer on your building",
                $"{buyerCompany.Name} offered {input.OfferedPrice.ToString("N2", CultureInfo.InvariantCulture)} {currencyCode} for {building.Name}.",
                new { buyer = buyerCompany.Name, price = NotificationArgs.Money(input.OfferedPrice), currency = currencyCode, building = building.Name }),
            gameState?.CurrentTick ?? 0,
            buildingId: building.Id,
            relatedEntityType: "BUILDING",
            relatedEntityId: building.Id);

        await db.SaveChangesAsync();

        // Reload with navigation for response
        offer.Building = building;
        offer.BuyerPlayer = await db.Players.FindAsync(userId) ?? new Player { DisplayName = "Unknown" };
        offer.BuyerCompany = buyerCompany;

        return offer;
    }
}
