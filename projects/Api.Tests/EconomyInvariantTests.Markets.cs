using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// Stock limit orders between a person and a company (full fill, partial fill, open reservation, cancellation) and a
    /// forex swap between a player's own currencies, with the invariants checked after every step.
    /// </summary>
    [Fact]
    public async Task LimitOrdersAndPersonalForex_KeepInvariants()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 606);
        var (person, company, forex) = (world.Players[0], world.Players[1], world.Players[3]);
        var issuer = world.Players[2].CompanyId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // An order settles from the first USD account it finds; the seeded company has two when the city currency is not USD.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var account in await db.BankAccounts.Where(a => a.CompanyId == company.CompanyId && a.CurrencyCode == "USD").ToListAsync())
            {
                account.Balance = 200_000m;
            }

            await db.SaveChangesAsync();
        }

        EconomySnapshot baseline;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            baseline = await EconomyInvariantChecker.TakeSnapshotAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }

        await ActAsPersonAsync(factory, person.CompanyId);
        await ActAsPersonAsync(factory, forex.CompanyId);
        await BuySharesAsync(client, person, issuer, "PERSON");
        await BuySharesAsync(client, company, issuer, "COMPANY");
        var books = await ReadBooksAsync(factory);
        Guid settlementId = default;
        async Task CheckRowsAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (settlementId == default)
            {
                settlementId = (await db.LimitOrders.AsNoTracking().FirstAsync(o => o.OwnerCompanyId == company.CompanyId)).SettlementBankAccountId;
            }

            // A buy order's reserve, fills and releases are all rows, so the account's statement adds up at every step.
            await AssertEachAccountMatchesItsRowsAsync(factory, books, settlementId);
        }

        var expectedPersonal = new Dictionary<(Guid, string), decimal>();
        async Task CheckAsync(string step)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var violations = await EconomyInvariantChecker.CheckAllAsync(db, baseline, expectedPersonal);
            Assert.True(violations.Count == 0, $"Invariants violated after {step}:\n{string.Join('\n', violations)}");
        }

        async Task<Guid> PlaceAsync(PlayerSlot player, string side, decimal price, int quantity)
        {
            var result = await TestHelpers.ExecuteGraphQlAsync(
                client,
                "mutation($input: PlaceLimitOrderInput!) { placeLimitOrder(input: $input) { id } }",
                new { input = new { stockSymbol = StockSymbolCodec.FromCompanyId(issuer), side, limitPrice = price, quantity } },
                player.Token);
            Assert.Null(DescribeError(result));
            await CheckAsync($"{side} {quantity} @ {price}");
            return result.GetProperty("data").GetProperty("placeLimitOrder").GetProperty("id").GetGuid();
        }

        await PlaceAsync(person, "SELL", 5m, 20);
        var partly = await PlaceAsync(company, "BUY", 6m, 30);
        await CheckRowsAsync(); // filled below the limit, the rest still reserved
        // Placing fills what crosses at once: 20 at 5, the other 10 stay reserved, and the person's sale holds back tax.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(20, (await db.LimitOrders.AsNoTracking().SingleAsync(o => o.Id == partly)).FilledQuantity);
            var sellerId = (await db.Companies.AsNoTracking().SingleAsync(c => c.Id == person.CompanyId)).PlayerId;
            var seller = await db.Players.AsNoTracking().SingleAsync(p => p.Id == sellerId);
            Assert.Equal(100m * GameConstants.PersonalStockSaleTaxRate, seller.PersonalTaxReserve);
        }

        await PlaceAsync(company, "SELL", 8m, 10);
        await PlaceAsync(person, "BUY", 9m, 10); // fills against the company's offer
        // Orders that already cross on the book (as after a lost placement race) are filled by the tick, tax included.
        Guid resting;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var seller = (await db.Companies.AsNoTracking().SingleAsync(c => c.Id == person.CompanyId)).PlayerId;
            var wallet = await db.BankAccounts.SingleAsync(a => a.PlayerId == seller && a.CurrencyCode == "USD" && a.BankBuildingId == null);
            var offer = new LimitOrder
            {
                Id = Guid.NewGuid(), CompanyId = issuer, StockSymbol = StockSymbolCodec.FromCompanyId(issuer), Side = LimitOrderSide.Sell,
                Status = LimitOrderStatus.Open, LimitPrice = 6m, Quantity = 5, OwnerPlayerId = seller,
                SettlementBankAccountId = wallet.Id, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow,
            };
            db.LimitOrders.Add(offer);
            resting = offer.Id;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);
        await CheckAsync("a tick that matches orders");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(LimitOrderStatus.Filled, (await db.LimitOrders.AsNoTracking().SingleAsync(o => o.Id == resting)).Status);
            var sellerId = (await db.Companies.AsNoTracking().SingleAsync(c => c.Id == person.CompanyId)).PlayerId;
            Assert.Equal(15m + 30m * GameConstants.PersonalStockSaleTaxRate, (await db.Players.AsNoTracking().SingleAsync(p => p.Id == sellerId)).PersonalTaxReserve);
        }


        Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
            client, "mutation($id: UUID!) { cancelLimitOrder(orderId: $id) { id } }", new { id = partly }, company.Token)));
        await CheckAsync("cancelling the partly filled order");
        await CheckRowsAsync();

        var swap = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: ExecuteForexSwapInput!) { executeForexSwap(input: $input) { __typename } }",
            new { input = new { fromCurrencyCode = "USD", toCurrencyCode = "EUR", amount = 100m } },
            forex.Token);
        Assert.Null(DescribeError(swap));

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var forexPlayerId = (await verify.Companies.AsNoTracking().SingleAsync(c => c.Id == forex.CompanyId)).PlayerId;
        var record = await verify.ForexTradeRecords.AsNoTracking().SingleAsync(r => r.PlayerId == forexPlayerId);
        Assert.Equal(100m, record.FromAmount);
        Assert.True(record.ToAmount > 0m);
        expectedPersonal[(forexPlayerId, "USD")] = -record.FromAmount;
        expectedPersonal[(forexPlayerId, "EUR")] = record.ToAmount;
        await CheckAsync("the personal forex swap");

        // The orders really traded: both fills are on record for the person, and nothing is left reserved.
        var personPlayerId = (await verify.Companies.AsNoTracking().SingleAsync(c => c.Id == person.CompanyId)).PlayerId;
        var trades = await verify.PersonTradeRecords.AsNoTracking().Where(t => t.PlayerId == personPlayerId).ToListAsync();
        Assert.Contains(trades, t => t.Direction == TradeDirection.Sell && t.ShareCount == 20m);
        Assert.Contains(trades, t => t.Direction == TradeDirection.Buy && t.ShareCount == 10m);
        Assert.False(await verify.LimitOrders.AnyAsync(o => o.ReservedCashRemaining != 0m));
    }

    [Fact]
    public async Task ClosingAnAccountWithAnOpenBuyOrder_IsRefused()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 707);
        var company = world.Players[1];
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Exactly the order's cost in each USD account, so whichever it settles from is left empty.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var account in await db.BankAccounts.Where(a => a.CompanyId == company.CompanyId && a.CurrencyCode == "USD").ToListAsync())
            {
                account.Balance = 60m;
            }

            await db.SaveChangesAsync();
        }

        Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: PlaceLimitOrderInput!) { placeLimitOrder(input: $input) { id } }",
            new { input = new { stockSymbol = StockSymbolCodec.FromCompanyId(world.Players[2].CompanyId), side = "BUY", limitPrice = 6m, quantity = 10 } },
            company.Token)));
        Guid emptied;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            emptied = (await db.LimitOrders.AsNoTracking().SingleAsync()).SettlementBankAccountId;
        }

        var closed = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: CloseCompanyBankAccountInput!) { closeCompanyBankAccount(input: $input) { id } }",
            new { input = new { bankAccountId = emptied } },
            company.Token);

        Assert.Equal("ACCOUNT_HAS_OPEN_ORDERS", DescribeError(closed));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOrderCannotBeBothFilledAndCancelled(bool cancelSavesFirst)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 808);
        var issuer = world.Players[2].CompanyId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Shareholdings.Add(new Shareholding { Id = Guid.NewGuid(), CompanyId = issuer, OwnerCompanyId = world.Players[0].CompanyId, ShareCount = 10m });
            foreach (var (player, side) in new[] { (world.Players[0], LimitOrderSide.Sell), (world.Players[1], LimitOrderSide.Buy) })
            {
                db.LimitOrders.Add(new LimitOrder
                {
                    Id = Guid.NewGuid(), CompanyId = issuer, Side = side, Status = LimitOrderStatus.Open, LimitPrice = 6m, Quantity = 10,
                    OwnerCompanyId = player.CompanyId, SettlementBankAccountId = player.AccountUsd,
                    ReservedCashRemaining = side == LimitOrderSide.Buy ? 60m : 0m, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow,
                });
            }

            await db.SaveChangesAsync();
        }

        await using var first = factory.Services.CreateAsyncScope();
        await using var second = factory.Services.CreateAsyncScope();
        var firstDb = first.ServiceProvider.GetRequiredService<AppDbContext>();
        var secondDb = second.ServiceProvider.GetRequiredService<AppDbContext>();
        // A cancellation and a match have both read the buy order before either saves.
        var order = await secondDb.LimitOrders.SingleAsync(o => o.Side == LimitOrderSide.Buy);
        var account = await secondDb.BankAccounts.SingleAsync(a => a.Id == order.SettlementBankAccountId);
        await StockLimitOrderMatchingService.MatchForCompanyAsync(firstDb, issuer, 1);
        StockLimitOrderMatchingService.CancelOrderAndRelease(secondDb, order, account, 1);
        var (winner, loser) = cancelSavesFirst ? (secondDb, firstDb) : (firstDb, secondDb);
        await winner.SaveChangesAsync();

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => loser.SaveChangesAsync());
    }

    [Fact]
    public async Task OrdersOfAndForARemovedCompany_AreCancelledWithTheirCashReturned()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var (removed, other) = (Guid.NewGuid(), Guid.NewGuid());
        var own = NewAccount(removed, "USD", 0m);
        var stranger = NewAccount(other, "USD", 1m);
        LimitOrder Order(Guid stock, Guid owner, Guid account) => new()
        {
            Id = Guid.NewGuid(), CompanyId = stock, OwnerCompanyId = owner, Side = LimitOrderSide.Buy,
            Status = LimitOrderStatus.Open, SettlementBankAccountId = account, ReservedCashRemaining = 5m,
        };
        db.BankAccounts.AddRange(own, stranger);
        var untouched = Order(other, other, stranger.Id);
        db.LimitOrders.AddRange(Order(other, removed, own.Id), Order(removed, other, stranger.Id), untouched);
        await db.SaveChangesAsync();

        await StockLimitOrderMatchingService.CancelOrdersInvolvingAsync(db, removed, 1);
        await db.SaveChangesAsync();

        Assert.Equal((5m, 6m), (own.Balance, stranger.Balance));
        Assert.Equal(untouched.Id, (await db.LimitOrders.SingleAsync(o => o.Status == LimitOrderStatus.Open)).Id);
    }

    [Fact]
    public void CancellingABuyOrder_RotatesTheRefundedAccountsToken()
    {
        var account = NewAccount(Guid.NewGuid(), "USD", 40m);
        var order = new LimitOrder { Side = LimitOrderSide.Buy, Status = LimitOrderStatus.Open, ReservedCashRemaining = 60m };
        var before = account.ConcurrencyToken;

        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        StockLimitOrderMatchingService.CancelOrderAndRelease(db, order, account, 1);

        Assert.Equal((100m, 0m), (account.Balance, order.ReservedCashRemaining));
        Assert.NotEqual(before, account.ConcurrencyToken);
    }

    [Fact]
    public async Task Checker_DetectsCashStrandedOnAClosedOrder()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        LimitOrder Order(string side, string status, decimal reserved) => new()
        {
            Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), Side = side, Status = status,
            SettlementBankAccountId = Guid.NewGuid(), ReservedCashRemaining = reserved,
        };
        LimitOrder[] stranded =
        [
            Order(LimitOrderSide.Buy, LimitOrderStatus.Filled, 3m),
            Order(LimitOrderSide.Buy, LimitOrderStatus.Cancelled, 3m),
            Order(LimitOrderSide.Sell, LimitOrderStatus.Open, 3m),
            Order(LimitOrderSide.Buy, LimitOrderStatus.Open, -3m),
        ];
        var fine = Order(LimitOrderSide.Buy, LimitOrderStatus.PartiallyFilled, 3m);
        db.LimitOrders.AddRange(stranded);
        db.LimitOrders.Add(fine);
        await db.SaveChangesAsync();

        var violations = await EconomyInvariantChecker.CheckOrderReservationsAsync(db);

        Assert.Equal(stranded.Length, violations.Count);
        Assert.All(stranded, order => Assert.Contains(violations, v => v.Contains(order.Id.ToString())));
    }

    private static async Task ActAsPersonAsync(ApiWebApplicationFactory factory, Guid companyId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var playerId = (await db.Companies.SingleAsync(c => c.Id == companyId)).PlayerId;
        var player = await db.Players.SingleAsync(p => p.Id == playerId);
        player.ActiveAccountType = AccountContextType.Person;
        player.ActiveCompanyId = null;
        await db.SaveChangesAsync();
    }

    private static async Task BuySharesAsync(HttpClient client, PlayerSlot buyer, Guid issuer, string accountType)
    {
        var result = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: BuySharesInput!) { buyShares(input: $input) { __typename } }",
            new
            {
                input = new
                {
                    companyId = issuer,
                    shareCount = 50m,
                    tradeAccountType = accountType,
                    tradeAccountCompanyId = accountType == "COMPANY" ? buyer.CompanyId : (Guid?)null,
                    bankAccountId = accountType == "COMPANY" ? buyer.AccountUsd : (Guid?)null,
                },
            },
            buyer.Token);
        Assert.Null(DescribeError(result));
    }
}
