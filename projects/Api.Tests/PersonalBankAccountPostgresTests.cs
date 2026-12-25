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
/// One wallet per currency and one open deposit per bank are enforced by filtered unique indexes, which EF InMemory
/// ignores, so they are checked on real PostgreSQL (opt-in locally, runs in CI).
/// </summary>
public sealed class PersonalBankAccountPostgresTests
{
    [PostgresFact]
    public async Task DepositsCoexistWithTheWallet_ButNeitherIsDuplicated()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!)
        {
            Database = $"wallet_{Guid.NewGuid():N}",
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync();
            var seed = Options.Create(new SeedDataOptions
            {
                AdminEmail = "admin@wallet-test.local", AdminDisplayName = "Wallet Test Admin", AdminPassword = "TestPassword123!",
            });
            await new AppDbInitializer(db, seed, TestHelpers.CreateFallbackNbsService()).InitializeAsync();

            var player = new Player { Id = Guid.NewGuid(), Email = "wallet@test.com", DisplayName = "Wallet", PasswordHash = "hash" };
            var company = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Bank Co" };
            var city = await db.Cities.OrderBy(c => c.Name).FirstAsync();
            Building Bank(string name) => new()
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.Bank, Name = name, BuiltAtUtc = DateTime.UtcNow,
            };
            var first = Bank("First");
            var second = Bank("Second");
            db.AddRange(player, company, first, second, Account(player.Id, null, 100m));
            await db.SaveChangesAsync();

            // Same currency as the wallet, at two banks.
            db.AddRange(Account(player.Id, first.Id, 1m), Account(player.Id, second.Id, 2m));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            Assert.Equal(100m, await PersonalBankAccountService.GetTrackedBalanceAsync(db, player.Id, "USD"));
            Assert.Equal(100m, (await PersonalBankAccountService.GetSettlementBalancesByPlayerIdAsync(db, [player.Id]))[player.Id]);

            await AssertDuplicateAsync(db, Account(player.Id, null, 0m));
            await AssertDuplicateAsync(db, Account(player.Id, first.Id, 0m));

            // A closed deposit does not block a new one at the same bank.
            var closed = await db.BankAccounts.SingleAsync(a => a.BankBuildingId == first.Id);
            closed.ClosedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
            db.BankAccounts.Add(Account(player.Id, first.Id, 0m));
            await db.SaveChangesAsync();
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    /// <summary>On PostgreSQL the lookups take a different path, which must still hand out rows that get saved.</summary>
    [PostgresFact]
    public async Task ADebitThroughAnyAccountLookup_IsSaved()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!)
        {
            Database = $"debit_{Guid.NewGuid():N}",
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var seed = new AppDbContext(options);
        try
        {
            await seed.Database.EnsureCreatedAsync();
            var player = new Player { Id = Guid.NewGuid(), Email = "debit@test.com", DisplayName = "Debit", PasswordHash = "hash" };
            var company = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Debit Co" };
            var city = new City { Id = Guid.NewGuid(), Name = "Debit City", CountryCode = "SK", CurrencyCode = "EUR" };
            var wallet = Account(player.Id, null, 100m);
            var treasury = Account(player.Id, null, 100m);
            treasury.PlayerId = null;
            treasury.CompanyId = company.Id;
            var building = new Building
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.Factory, Name = "Plant",
                BankAccountId = treasury.Id, BuiltAtUtc = DateTime.UtcNow,
            };
            // Older rows that must be passed over: the company's base capital and a closed account.
            var deposit = Account(player.Id, building.Id, 100m);
            deposit.PlayerId = null;
            deposit.CompanyId = company.Id;
            deposit.IsBaseCapitalDeposit = true;
            deposit.CreatedAtUtc = DateTime.UtcNow.AddDays(-2);
            var closed = Account(player.Id, null, 100m);
            closed.PlayerId = null;
            closed.CompanyId = company.Id;
            closed.ClosedAtUtc = DateTime.UtcNow;
            closed.CreatedAtUtc = DateTime.UtcNow.AddDays(-2);
            seed.AddRange(player, company, city, wallet, treasury, building, deposit, closed);
            await seed.SaveChangesAsync();

            async Task DebitAsync(Func<AppDbContext, Task<BankAccount>> find)
            {
                await using var db = new AppDbContext(options);
                (await find(db)).Balance -= 10m;
                await db.SaveChangesAsync();
            }

            await DebitAsync(async db => (await PersonalBankAccountService.GetTrackedAccountAsync(db, player.Id, "USD"))!);
            await DebitAsync(db => BuildingBankAccountProvisioning.EnsureCompanyCurrencyAccountAsync(db, company.Id, "USD"));
            await DebitAsync(async db => await BuildingBankAccountProvisioning.EnsureBuildingAssignedAccountAsync(
                db, await db.Buildings.SingleAsync(b => b.Id == building.Id)));

            await using (var reader = new AppDbContext(options))
            {
                Assert.Equal(90m, await PersonalBankAccountService.GetTrackedBalanceAsync(reader, player.Id, "USD"));
                Assert.Empty(reader.ChangeTracker.Entries());
            }

            await using var verify = new AppDbContext(options);
            Assert.Equal(90m, (await verify.BankAccounts.SingleAsync(a => a.Id == wallet.Id)).Balance);
            Assert.Equal(80m, (await verify.BankAccounts.SingleAsync(a => a.Id == treasury.Id)).Balance);
        }
        finally
        {
            await seed.Database.EnsureDeletedAsync();
        }
    }

    private static BankAccount Account(Guid playerId, Guid? bankId, decimal balance) => new()
    {
        Id = Guid.NewGuid(), PlayerId = playerId, BankBuildingId = bankId, CurrencyCode = "USD", Balance = balance,
        AccountNumber = Random.Shared.NextInt64(1_000_000_000_000_000, 9_999_999_999_999_999).ToString(),
        CreatedAtUtc = DateTime.UtcNow,
    };

    private static async Task AssertDuplicateAsync(AppDbContext db, BankAccount account)
    {
        db.BankAccounts.Add(account);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
        db.ChangeTracker.Clear();
    }
}
