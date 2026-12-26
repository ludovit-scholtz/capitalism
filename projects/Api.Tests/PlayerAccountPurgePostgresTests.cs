using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Api.Configuration;
using Microsoft.Extensions.Options;

namespace Api.Tests;

/// <summary>
/// The purge deletes bank accounts that limit orders reference with a restricting foreign key. EF InMemory does not enforce
/// foreign keys, so this is proven on real PostgreSQL (opt-in locally, runs in CI).
/// </summary>
public sealed class PlayerAccountPurgePostgresTests
{
    [PostgresFact]
    public async Task PurgeAsync_RemovesLimitOrdersAndExecutionsSettledOnThePlayersAccounts()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!)
        {
            Database = $"purge_{Guid.NewGuid():N}",
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync();
            // The real startup path: migrations alone leave some id columns as text, which the initializer converts to uuid.
            await new AppDbInitializer(db, SeedOptions(), TestHelpers.CreateFallbackNbsService()).InitializeAsync();

            var victim = new Player { Id = Guid.NewGuid(), Email = "victim@test.com", DisplayName = "Victim", PasswordHash = "hash" };
            var other = new Player { Id = Guid.NewGuid(), Email = "other@test.com", DisplayName = "Other", PasswordHash = "hash" };
            var issuer = new Company { Id = Guid.NewGuid(), PlayerId = other.Id, Name = "Issuer" };
            var victimCompany = new Company { Id = Guid.NewGuid(), PlayerId = victim.Id, Name = "Victim Co" };
            var wallet = Account("1111111111111111", victim.Id);
            var otherWallet = Account("2222222222222222", other.Id);
            var buy = Order(issuer.Id, LimitOrderSide.Buy, victim.Id, wallet.Id);
            var sell = Order(issuer.Id, LimitOrderSide.Sell, other.Id, otherWallet.Id);
            // Another player's open buy order for the victim company's shares, with cash reserved.
            var onVictimStock = Order(victimCompany.Id, LimitOrderSide.Buy, other.Id, otherWallet.Id);
            onVictimStock.ReservedCashRemaining = 25m;
            // An order the victim's company placed that settles on an account which survives the purge.
            var byVictimCompany = Order(issuer.Id, LimitOrderSide.Sell, other.Id, otherWallet.Id);
            byVictimCompany.OwnerPlayerId = null;
            byVictimCompany.OwnerCompanyId = victimCompany.Id;
            db.AddRange(victim, other, issuer, victimCompany, wallet, otherWallet, buy, sell, onVictimStock, byVictimCompany);
            db.LimitOrderExecutions.Add(new LimitOrderExecution
            {
                Id = Guid.NewGuid(), CompanyId = issuer.Id, BuyOrderId = buy.Id, SellOrderId = sell.Id,
                Quantity = 1, Price = 1m, ExecutedAtTick = 1,
            });
            // The victim owns a bank and once changed its deposit rate.
            var city = await db.Cities.OrderBy(c => c.Name).FirstAsync();
            var bank = new Building
            {
                Id = Guid.NewGuid(), CompanyId = victimCompany.Id, CityId = city.Id, Type = BuildingType.Bank, Name = "Victim Bank", IsForSale = true, AskingPrice = 100m,
                Latitude = city.Latitude, Longitude = city.Longitude, BuiltAtUtc = DateTime.UtcNow,
            };
            db.Buildings.Add(bank);
            db.BankDepositRateHistories.Add(new BankDepositRateHistory
            {
                Id = Guid.NewGuid(), BankBuildingId = bank.Id, ChangedByPlayerId = victim.Id, NewRatePercent = 3m,
            });
            // Another player's offers on a bank that passes to the government and on a factory that is destroyed.
            var factory = new Building
            {
                Id = Guid.NewGuid(), CompanyId = victimCompany.Id, CityId = city.Id, Type = BuildingType.Factory, Name = "Victim Factory",
                Latitude = city.Latitude, Longitude = city.Longitude, BuiltAtUtc = DateTime.UtcNow,
            };
            var buyerAccount = new BankAccount
            {
                Id = Guid.NewGuid(), AccountNumber = "3333333333333333", CurrencyCode = "USD", Balance = 10m, CompanyId = issuer.Id,
            };
            BuildingSaleOffer Offer(Building building, decimal amount) => new()
            {
                Id = Guid.NewGuid(), BuildingId = building.Id, BuyerPlayerId = other.Id, BuyerCompanyId = issuer.Id,
                OfferedPrice = amount, EscrowAmount = amount, EscrowCurrencyCode = "USD",
            };
            db.AddRange(factory, buyerAccount, Offer(bank, 30m), Offer(factory, 20m));
            await db.SaveChangesAsync();

            var result = await new PlayerAccountPurgeService(db).PurgeAsync(victim.Email, CancellationToken.None);

            Assert.True(result.PlayerFound);
            Assert.Equal(60m, (await db.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == buyerAccount.Id)).Balance);
            Assert.False((await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == bank.Id)).IsForSale);
            var left = await db.BuildingSaleOffers.AsNoTracking().SingleAsync();
            Assert.Equal((bank.Id, BuildingSaleOfferStatus.Rejected, 0m), (left.BuildingId, left.Status, left.EscrowAmount));
            Assert.False(await db.BankAccounts.AsNoTracking().AnyAsync(a => a.Id == wallet.Id));
            Assert.Equal(sell.Id, (await db.LimitOrders.AsNoTracking().SingleAsync()).Id);
            Assert.False(await db.LimitOrderExecutions.AsNoTracking().AnyAsync());
            Assert.Equal(125m, (await db.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == otherWallet.Id)).Balance);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static IOptions<SeedDataOptions> SeedOptions() => Options.Create(new SeedDataOptions
    {
        AdminEmail = "admin@purge-test.local",
        AdminDisplayName = "Purge Test Admin",
        AdminPassword = "TestPassword123!",
    });

    private static BankAccount Account(string number, Guid playerId)
        => new() { Id = Guid.NewGuid(), AccountNumber = number, CurrencyCode = "USD", Balance = 100m, PlayerId = playerId };

    private static LimitOrder Order(Guid companyId, string side, Guid ownerPlayerId, Guid accountId) => new()
    {
        Id = Guid.NewGuid(), CompanyId = companyId, Side = side, OwnerPlayerId = ownerPlayerId,
        SettlementBankAccountId = accountId, LimitPrice = 1m, Quantity = 1,
    };
}
