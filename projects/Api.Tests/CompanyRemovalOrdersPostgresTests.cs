using Api.Configuration;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Api.Tests;

/// <summary>
/// Trade records hold on to their orders by a restricting foreign key, which EF InMemory ignores, so removing a company
/// with a partly filled order for its shares is checked on real PostgreSQL (opt-in locally, runs in CI).
/// </summary>
public sealed class CompanyRemovalOrdersPostgresTests
{
    [PostgresFact]
    public async Task CompanyWithATradedOrderForItsShares_CanBeRemovedAndTheCashReturns()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!)
        {
            Database = $"removal_{Guid.NewGuid():N}",
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync();
            var seed = Options.Create(new SeedDataOptions
            {
                AdminEmail = "admin@removal-test.local", AdminDisplayName = "Removal Test Admin", AdminPassword = "TestPassword123!",
            });
            await new AppDbInitializer(db, seed, TestHelpers.CreateFallbackNbsService()).InitializeAsync();

            var player = new Player { Id = Guid.NewGuid(), Email = "removal@test.com", DisplayName = "Removal", PasswordHash = "hash" };
            var absorbed = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Absorbed" };
            var buyer = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Buyer" };
            var account = new BankAccount
            {
                Id = Guid.NewGuid(), CompanyId = buyer.Id, CurrencyCode = "USD", Balance = 10m,
                AccountNumber = "4444444444444444", CreatedAtUtc = DateTime.UtcNow,
            };
            LimitOrder Order(string side, string status, decimal reserved) => new()
            {
                Id = Guid.NewGuid(), CompanyId = absorbed.Id, OwnerCompanyId = buyer.Id, SettlementBankAccountId = account.Id,
                StockSymbol = "X", Side = side, Status = status, LimitPrice = 1m, Quantity = 30, ReservedCashRemaining = reserved,
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow,
            };
            var buy = Order(LimitOrderSide.Buy, LimitOrderStatus.PartiallyFilled, 10m);
            var sell = Order(LimitOrderSide.Sell, LimitOrderStatus.Filled, 0m);
            db.AddRange(player, absorbed, buyer, account, buy, sell);
            db.LimitOrderExecutions.Add(new LimitOrderExecution
            {
                Id = Guid.NewGuid(), CompanyId = absorbed.Id, StockSymbol = "X", BuyOrderId = buy.Id, SellOrderId = sell.Id,
                Price = 1m, Quantity = 20, ExecutedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            await StockLimitOrderMatchingService.CancelOrdersInvolvingAsync(db, absorbed.Id, 1);
            db.Companies.Remove(await db.Companies.SingleAsync(c => c.Id == absorbed.Id));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            Assert.Equal(20m, (await db.BankAccounts.SingleAsync(a => a.Id == account.Id)).Balance);
            Assert.False(await db.LimitOrders.AnyAsync(o => o.CompanyId == absorbed.Id));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
