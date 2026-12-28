using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>A statement shows the same balance for a row however it is filtered, and old resting orders get their row.</summary>
public sealed class StatementRowsTests
{
    [Fact]
    public async Task ATickFilter_DoesNotChangeTheRunningBalanceOfARow()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var register = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"statement-{Guid.NewGuid():N}@test.com", displayName = "Statement", password = "Password1!" } });
        var payload = register.GetProperty("data").GetProperty("register");
        var token = payload.GetProperty("token").GetString()!;
        var playerId = payload.GetProperty("player").GetProperty("id").GetGuid();

        var companyId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Companies.Add(new Company { Id = companyId, PlayerId = playerId, Name = "Statement Co", FoundedAtUtc = DateTime.UtcNow });
            db.BankAccounts.Add(new BankAccount
            {
                Id = accountId, CompanyId = companyId, CurrencyCode = "EUR", Balance = 160m, AccountNumber = "7777000077770000",
            });
            foreach (var (tick, amount) in new[] { (1L, 50m), (5L, -20m), (9L, 30m) })
            {
                db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, BankAccountId = accountId, Category = LedgerCategory.Other,
                    Description = "row", Amount = amount, RecordedAtTick = tick, RecordedAtUtc = DateTime.UtcNow,
                });
            }

            await db.SaveChangesAsync();
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(
            client,
            """
            query($companyId: UUID, $accountId: UUID) {
              bankStatement(companyId: $companyId, accountId: $accountId, fromTick: 2, toTick: 6) {
                totalEntries rows { amount runningBalance }
              }
            }
            """,
            new { companyId, accountId },
            token);

        var statement = result.GetProperty("data").GetProperty("bankStatement");
        Assert.Equal(1, statement.GetProperty("totalEntries").GetInt32());
        var row = Assert.Single(statement.GetProperty("rows").EnumerateArray().ToList());
        Assert.Equal(-20m, row.GetProperty("amount").GetDecimal());
        Assert.Equal(130m, row.GetProperty("runningBalance").GetDecimal()); // 160 today, less the 30 that came later
    }

    [Fact]
    public async Task PurgingAnIssuer_ShowsTheReservedCashComingBack()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var victim = new Player { Id = Guid.NewGuid(), Email = "gone@test.com", DisplayName = "Gone", PasswordHash = "h" };
        var issuer = new Company { Id = Guid.NewGuid(), PlayerId = victim.Id, Name = "Issuer" };
        var buyer = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Buyer" };
        var account = new BankAccount
        {
            Id = Guid.NewGuid(), CompanyId = buyer.Id, CurrencyCode = "USD", Balance = 40m, AccountNumber = "1234123412341234",
        };
        db.AddRange(victim, issuer, buyer, account, new LimitOrder
        {
            Id = Guid.NewGuid(), CompanyId = issuer.Id, StockSymbol = "X", Side = LimitOrderSide.Buy, Status = LimitOrderStatus.Open,
            LimitPrice = 6m, Quantity = 10, OwnerCompanyId = buyer.Id, SettlementBankAccountId = account.Id, ReservedCashRemaining = 60m,
        });
        await db.SaveChangesAsync();

        await new PlayerAccountPurgeService(db).PurgeAsync(victim.Email, CancellationToken.None);

        Assert.Equal(100m, account.Balance);
        Assert.Equal(60m, Assert.Single(await db.LedgerEntries.ToListAsync()).Amount);
    }

    [Fact]
    public async Task RestingBuyOrdersFromBeforeReserveRows_GetOneOnStart()
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        LimitOrder Order(decimal reserved, string status, Guid? company) => new()
        {
            Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), StockSymbol = "X", Side = LimitOrderSide.Buy, Status = status,
            LimitPrice = 1m, Quantity = 10, OwnerCompanyId = company, OwnerPlayerId = company is null ? Guid.NewGuid() : null,
            SettlementBankAccountId = Guid.NewGuid(), ReservedCashRemaining = reserved,
        };
        var resting = Order(60m, LimitOrderStatus.PartiallyFilled, Guid.NewGuid());
        db.LimitOrders.AddRange(resting, Order(0m, LimitOrderStatus.Filled, Guid.NewGuid()), Order(5m, LimitOrderStatus.Open, null));
        await db.SaveChangesAsync();

        await AppDbInitializer.AddMissingOrderReserveRowsAsync(db);
        await AppDbInitializer.AddMissingOrderReserveRowsAsync(db);

        var row = Assert.Single(await db.LedgerEntries.ToListAsync());
        Assert.Equal((-60m, resting.SettlementBankAccountId), (row.Amount, row.BankAccountId!.Value));
    }
}
