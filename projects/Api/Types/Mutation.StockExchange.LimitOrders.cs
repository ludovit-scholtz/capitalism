using Api.Data;
using Api.Data.Entities;
using Api.Security;
using Api.Utilities;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Mutation
{
    [Authorize]
    public async Task<LimitOrderResult> PlaceLimitOrder(
        PlaceLimitOrderInput input,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization)
    {
        if (input.Quantity <= 0)
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Order quantity must be greater than zero.").SetCode("INVALID_ORDER_QUANTITY").Build());
        }

        if (input.LimitPrice <= 0m)
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Limit price must be greater than zero.").SetCode("INVALID_LIMIT_PRICE").Build());
        }

        var side = LimitOrderSide.Normalize(input.Side);
        if (!LimitOrderSide.IsValid(side))
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Order side must be BUY or SELL.").SetCode("INVALID_ORDER_SIDE").Build());
        }

        if (!StockSymbolCodec.TryParseCompanyId(input.StockSymbol, out var companyId))
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Invalid stock symbol.").SetCode("INVALID_STOCK_SYMBOL").Build());
        }

        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(httpContextAccessor.HttpContext.RequestAborted);
        var player = await db.Players.FirstOrDefaultAsync(candidate => candidate.Id == userId)
            ?? throw new GraphQLException(ErrorBuilder.New().SetMessage("Player not found.").SetCode("PLAYER_NOT_FOUND").Build());
        var account = await ResolveActiveTradingAccountAsync(db, player, httpContextAccessor.HttpContext.User);
        var currentTick = await GetCurrentTickAsync(db);
        var company = await db.Companies.FirstOrDefaultAsync(candidate => candidate.Id == companyId)
            ?? throw new GraphQLException(ErrorBuilder.New().SetMessage("Company not found.").SetCode("COMPANY_NOT_FOUND").Build());

        var governmentCompanyIds = await GovernmentCompanyQueries.GetGovernmentCompanyIdsAsync(db);
        if (IsGovernmentCompany(governmentCompanyIds, company))
        {
            throw CreateGovernmentSharesNotTradeableException();
        }

        var settlementAccount = input.BankAccountId.HasValue
            ? await ResolveTradeSettlementBankAccountAsync(
                db, player, account, input.BankAccountId, "USD", objectAuthorization, httpContextAccessor.HttpContext.RequestAborted)
            : await ResolveDefaultUsdSettlementAccountAsync(db, player, account);
        var limitPrice = decimal.Round(input.LimitPrice, 4, MidpointRounding.AwayFromZero);
        var quantity = input.Quantity;
        var ownerPlayerId = account.Company is null ? player.Id : (Guid?)null;
        var ownerCompanyId = account.Company?.Id;

        if (side == LimitOrderSide.Buy)
        {
            var reserveRequired = StockLimitOrderMatchingService.ComputeReservedBuyCash(limitPrice, quantity);
            if (PersonalBankAccountService.GetSpendableBalance(player, settlementAccount) < reserveRequired)
            {
                throw new GraphQLException(ErrorBuilder.New().SetMessage("Insufficient selected account balance to reserve this buy limit order.").SetCode("INSUFFICIENT_FUNDS").Build());
            }

            settlementAccount.Balance -= reserveRequired;
            db.NoteWalletMovement(settlementAccount.Id, WalletMovement.OrderReserve(StockSymbolCodec.FromCompanyId(companyId), -reserveRequired), -reserveRequired);
        }
        else
        {
            var holding = await db.Shareholdings.FirstOrDefaultAsync(candidate =>
                candidate.CompanyId == companyId
                && candidate.OwnerPlayerId == ownerPlayerId
                && candidate.OwnerCompanyId == ownerCompanyId);
            var ownedShares = holding?.ShareCount ?? 0m;
            var reservedShares = await StockLimitOrderMatchingService.GetReservedSellSharesAsync(
                db,
                companyId,
                ownerPlayerId,
                ownerCompanyId);
            if (ownedShares < (long)quantity + reservedShares)
            {
                throw new GraphQLException(ErrorBuilder.New().SetMessage("Insufficient shares for this sell limit order.").SetCode("INSUFFICIENT_SHARES").Build());
            }
        }

        var order = new LimitOrder
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            StockSymbol = StockSymbolCodec.FromCompanyId(companyId),
            Side = side,
            LimitPrice = limitPrice,
            Quantity = quantity,
            FilledQuantity = 0,
            Status = LimitOrderStatus.Open,
            OwnerPlayerId = ownerPlayerId,
            OwnerCompanyId = ownerCompanyId,
            SettlementBankAccountId = settlementAccount.Id,
            ReservedCashRemaining = side == LimitOrderSide.Buy ? StockLimitOrderMatchingService.ComputeReservedBuyCash(limitPrice, quantity) : 0m,
            CreatedAtTick = currentTick,
            UpdatedAtTick = currentTick,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        };
        db.LimitOrders.Add(order);
        if (side == LimitOrderSide.Buy)
        {
            StockLimitOrderMatchingService.RecordReserve(db, order, -order.ReservedCashRemaining, currentTick);
            // A transfer that read the balance before the reservation must not save over it.
            settlementAccount.ConcurrencyToken = Guid.NewGuid();
        }

        // Matching reads the order book from the database, so the new order has to be on it first.
        await SaveOrderChangeAsync(db);
        try
        {
            await StockLimitOrderMatchingService.MatchForCompanyAsync(db, companyId, currentTick);
            await db.SaveChangesAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The order is committed, so reporting a failure would invite a second one. It rests until the next tick.
            db.ChangeTracker.Clear();
            httpContextAccessor.HttpContext.RequestServices.GetRequiredService<ILogger<Mutation>>()
                .LogWarning(ex, "Matching the new stock order {OrderId} failed.", order.Id);
        }

        return await BuildLimitOrderResultAsync(db, order.Id);
    }

    [Authorize]
    public async Task<LimitOrderResult> CancelLimitOrder(
        Guid orderId,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor,
        [Service] ObjectAuthorizationService objectAuthorization)
    {
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(httpContextAccessor.HttpContext.RequestAborted);
        var player = await db.Players
            .Include(candidate => candidate.Companies)
            .FirstOrDefaultAsync(candidate => candidate.Id == userId)
            ?? throw new GraphQLException(ErrorBuilder.New().SetMessage("Player not found.").SetCode("PLAYER_NOT_FOUND").Build());

        var companyIds = player.Companies.Select(company => company.Id).ToHashSet();
        var order = await objectAuthorization.RequireOwnedAsync(
            actorUserId: player.Id,
            requestedObjectType: "limit_order",
            requestedObjectId: orderId,
            loadEntityAsync: token => db.LimitOrders
                .Include(candidate => candidate.Company)
                .FirstOrDefaultAsync(candidate => candidate.Id == orderId, token),
            isOwnedByActor: candidate =>
                candidate.OwnerPlayerId == player.Id
                || (candidate.OwnerCompanyId.HasValue && companyIds.Contains(candidate.OwnerCompanyId.Value)),
            cancellationToken: httpContextAccessor.HttpContext!.RequestAborted);

        if (order.Status is LimitOrderStatus.Filled or LimitOrderStatus.Cancelled)
        {
            throw new GraphQLException(ErrorBuilder.New().SetMessage("Filled or cancelled orders cannot be cancelled again.").SetCode("ORDER_NOT_CANCELLABLE").Build());
        }

        var settlementAccount = await db.BankAccounts.FirstOrDefaultAsync(candidate => candidate.Id == order.SettlementBankAccountId)
            ?? throw new GraphQLException(ErrorBuilder.New().SetMessage("Settlement account not found.").SetCode("BANK_ACCOUNT_NOT_FOUND").Build());

        var currentTick = await GetCurrentTickAsync(db);
        await StockLimitOrderMatchingService.CancelAndRefundAsync(db, order, settlementAccount, currentTick);
        await SaveOrderChangeAsync(db);

        return await BuildLimitOrderResultAsync(db, order.Id);
    }

    private static async Task SaveOrderChangeAsync(AppDbContext db)
    {
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new GraphQLException(ErrorBuilder.New()
                .SetMessage("The order or its account changed at the same moment. Please try again.")
                .SetCode("CONCURRENT_MODIFICATION")
                .Build());
        }
    }

    private static async Task<BankAccount> ResolveDefaultUsdSettlementAccountAsync(
        AppDbContext db,
        Player player,
        ActiveTradingAccount account)
    {
        BankAccount? usdAccount;
        if (account.Company is null)
        {
            usdAccount = await db.BankAccounts
                .FirstOrDefaultAsync(candidate =>
                    candidate.PlayerId == player.Id
                    && candidate.BankBuildingId == null
                    && candidate.ClosedAtUtc == null
                    && candidate.CurrencyCode == "USD");
        }
        else
        {
            usdAccount = await db.BankAccounts
                .Where(candidate =>
                    candidate.CompanyId == account.Company.Id
                    && candidate.ClosedAtUtc == null
                    && candidate.CurrencyCode == "USD"
                    // Never a bank deposit (see BankAccount.IsBankDeposit).
                    && (candidate.BankBuildingId == null
                        || (candidate.DepositedAtTick == null && !candidate.IsBaseCapitalDeposit)))
                // The fullest, so that a trade is not refused while another account could pay it.
                .OrderByDescending(candidate => candidate.Balance)
                .ThenBy(candidate => candidate.CreatedAtUtc)
                .ThenBy(candidate => candidate.Id)
                .FirstOrDefaultAsync();
        }

        if (usdAccount is null)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage("A USD settlement account is required to trade shares.")
                    .SetCode("BANK_ACCOUNT_REQUIRED")
                    .Build());
        }

        return usdAccount;
    }

    private static async Task<LimitOrderResult> BuildLimitOrderResultAsync(AppDbContext db, Guid orderId)
    {
        var order = await db.LimitOrders
            .AsNoTracking()
            .Include(candidate => candidate.Company)
            .FirstAsync(candidate => candidate.Id == orderId);

        return new LimitOrderResult
        {
            Id = order.Id,
            CompanyId = order.CompanyId,
            CompanyName = order.Company.Name,
            StockSymbol = order.StockSymbol,
            Side = order.Side,
            LimitPrice = order.LimitPrice,
            Quantity = order.Quantity,
            FilledQuantity = order.FilledQuantity,
            RemainingQuantity = Math.Max(0, order.Quantity - order.FilledQuantity),
            Status = order.Status,
            CreatedAtTick = order.CreatedAtTick,
            UpdatedAtTick = order.UpdatedAtTick,
        };
    }
}
