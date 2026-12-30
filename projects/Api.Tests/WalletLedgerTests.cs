using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed class WalletLedgerTests
{
    [Fact]
    public async Task EveryPersonalBalanceChange_IsRecorded_AndTheStatementAddsUp()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var (token, playerId) = await RegisterAsync(client);
        Guid walletId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var player = await db.Players.SingleAsync(p => p.Id == playerId);
            var wallet = await db.BankAccounts.SingleAsync(a => a.PlayerId == playerId && a.CurrencyCode == "USD");
            walletId = wallet.Id;

            // A described movement and an undescribed one in the same save.
            await PersonalBankAccountService.DebitTrackedGrossCashAsync(db, player, 100m, movement: WalletMovement.Tax);
            wallet.Balance += 30m;
            await db.SaveChangesAsync();

            // Movements that cancel each other out are still shown.
            await PersonalBankAccountService.DebitTrackedGrossCashAsync(db, player, 5m, movement: WalletMovement.Tax);
            await PersonalBankAccountService.CreditTrackedGrossCashAsync(db, player, 5m, movement: WalletMovement.Dividend("Acme"));
            await db.SaveChangesAsync();

            var rows = await db.WalletEntries.AsNoTracking().Where(e => e.BankAccountId == walletId).ToListAsync();
            Assert.Equal(wallet.Balance, rows.Sum(e => e.Amount));
            Assert.Single(rows, e => e.IsOpening);
        }

        var statement = await StatementAsync(client, token, walletId);

        Assert.Equal(
            [LedgerCategory.BankAccountTransferIn, LedgerCategory.Other, LedgerCategory.Tax, LedgerCategory.Tax, LedgerCategory.Dividend],
            statement.Select(row => row.Category).ToArray());
        Assert.Equal(statement.Sum(row => row.Amount), statement[^1].RunningBalance);
    }

    [Fact]
    public async Task HistoryFromBeforeRowsWereRecorded_IsBackfilledOnce()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var (token, playerId) = await RegisterAsync(client);
        Guid walletId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var player = await db.Players.SingleAsync(p => p.Id == playerId);
            walletId = (await db.BankAccounts.SingleAsync(a => a.PlayerId == playerId && a.CurrencyCode == "USD")).Id;
            // As an account from before: no rows, only the dividend record.
            db.WalletEntries.RemoveRange(db.WalletEntries);
            db.DividendPayments.Add(new DividendPayment
            {
                Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), RecipientPlayerId = playerId, TotalAmount = 7m, RecordedAtTick = 1,
            });
            // Founder rows: the first-company grant took nothing from the wallet, a restart took what it states.
            var companyId = Guid.NewGuid();
            db.Companies.Add(new Company { Id = companyId, PlayerId = playerId, Name = "Founded" });
            foreach (var description in new[] { "Initial founder company funding", "Founder contribution: 30,000 USD → 27,000 EUR (FX 0.9000)" })
            {
                db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, Category = LedgerCategory.FounderContribution,
                    Description = description, Amount = 1m, RecordedAtTick = 2,
                });
            }
            await db.SaveChangesAsync();

            db.LimitOrders.Add(new LimitOrder
            {
                Id = Guid.NewGuid(), OwnerPlayerId = playerId, SettlementBankAccountId = walletId, CompanyId = companyId,
                StockSymbol = StockSymbolCodec.FromCompanyId(companyId), Side = LimitOrderSide.Buy, Status = LimitOrderStatus.Open,
                Quantity = 5, LimitPrice = 100m, ReservedCashRemaining = 500m, CreatedAtTick = 3,
            });
            await db.SaveChangesAsync();
            await AppDbInitializer.BackfillWalletHistoryAsync(db);
            await AppDbInitializer.BackfillWalletHistoryAsync(db);

            (await db.GameStates.SingleAsync()).CurrentTick = 10;
            // A dividend in cents after rounding, with its record: it gets one row and nothing is rebuilt for it.
            await PersonalBankAccountService.CreditTrackedGrossCashAsync(db, player, 9.0040m, movement: WalletMovement.Dividend("Acme"));
            db.DividendPayments.Add(new DividendPayment
            {
                Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), RecipientPlayerId = playerId, TotalAmount = 9.0040m, RecordedAtTick = 1,
            });
            await db.SaveChangesAsync();
        }

        var amounts = (await StatementAsync(client, token, walletId)).Select(row => row.Amount).ToArray();

        Assert.Equal([200_000m, 7m, -30_000m, -500m, 9m], amounts);
    }

    [Fact]
    public async Task ABuyOrder_ShowsTheCashSetAsideOnce_AndItsRelease()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var (token, playerId) = await RegisterAsync(client);
        var (_, ownerId) = await RegisterAsync(client);
        Guid walletId, companyId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            walletId = (await db.BankAccounts.SingleAsync(a => a.PlayerId == playerId && a.CurrencyCode == "USD")).Id;
            db.Companies.Add(new Company { Id = companyId, PlayerId = ownerId, Name = "Listed", TotalSharesIssued = 1_000m });
            await db.SaveChangesAsync();
        }

        var placed = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: PlaceLimitOrderInput!) { placeLimitOrder(input: $input) { id } }",
            new { input = new { stockSymbol = StockSymbolCodec.FromCompanyId(companyId), side = "BUY", limitPrice = 10m, quantity = 5 } },
            token);
        var orderId = placed.GetProperty("data").GetProperty("placeLimitOrder").GetProperty("id").GetGuid();
        await TestHelpers.ExecuteGraphQlAsync(
            client, "mutation($id: UUID!) { cancelLimitOrder(orderId: $id) { id } }", new { id = orderId }, token);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // The rows keep the company's name after it is gone.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Companies.Remove(await db.Companies.SingleAsync(c => c.Id == companyId));
            await db.SaveChangesAsync();
            var reserves = await db.WalletEntries.AsNoTracking()
                .Where(e => e.BankAccountId == walletId && e.Category == LedgerCategory.StockOrderReserve).ToListAsync();
            Assert.All(reserves, row => Assert.Contains("Listed", row.Description));
        }

        var rows = await StatementAsync(client, token, walletId);

        Assert.Equal(
            [LedgerCategory.BankAccountTransferIn, LedgerCategory.StockOrderReserve, LedgerCategory.StockOrderReserve],
            rows.Select(row => row.Category).ToArray());
        Assert.True(rows[1].Amount < 0m);
        Assert.Equal(-rows[1].Amount, rows[2].Amount);
    }

    [Fact]
    public async Task ADescriptionLeftFromBeforeTheTrackerWasCleared_IsNotRecorded()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var (_, playerId) = await RegisterAsync(client);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var player = await db.Players.SingleAsync(p => p.Id == playerId);
        await PersonalBankAccountService.DebitTrackedGrossCashAsync(db, player, 100m, movement: WalletMovement.Tax);
        db.ChangeTracker.Clear();

        var wallet = await db.BankAccounts.SingleAsync(a => a.PlayerId == playerId && a.CurrencyCode == "USD");
        wallet.Balance += 1m;
        await db.SaveChangesAsync();

        var rows = await db.WalletEntries.AsNoTracking().Where(e => e.BankAccountId == wallet.Id && !e.IsOpening).ToListAsync();
        Assert.Equal(1m, Assert.Single(rows).Amount);
    }

    [Fact]
    public void ALongTransferNote_IsShortened_AndStillNamesTheOtherSide()
    {
        // The emoji straddles the cut and must go as a whole.
        var movement = WalletMovement.TransferOut(new string('a', 149) + "\U0001F600" + new string('b', 300), "Acme");

        Assert.Equal(new string('a', 149) + " → Acme", movement.Description);
    }

    private static async Task<(string Token, Guid PlayerId)> RegisterAsync(HttpClient client)
    {
        var response = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"{Guid.NewGuid():N}@example.com", displayName = "Saver", password = "Passw0rd!123" } });
        var result = response.GetProperty("data").GetProperty("register");
        return (result.GetProperty("token").GetString()!, result.GetProperty("player").GetProperty("id").GetGuid());
    }

    /// <returns>The statement's rows, oldest first.</returns>
    private static async Task<List<(string Category, decimal Amount, decimal RunningBalance)>> StatementAsync(
        HttpClient client, string token, Guid accountId)
    {
        var response = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "query($a: UUID) { bankStatement(accountId: $a) { rows { category amount runningBalance } } }",
            new { a = accountId },
            token);
        return response.GetProperty("data").GetProperty("bankStatement").GetProperty("rows").EnumerateArray()
            .Select(row => (row.GetProperty("category").GetString()!, row.GetProperty("amount").GetDecimal(),
                row.GetProperty("runningBalance").GetDecimal()))
            .Reverse()
            .ToList();
    }
}
