using Api.Configuration;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Types;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Api.Tests;

/// <summary>
/// The sold-out shop list joins and groups sales, which EF InMemory runs whether or not a relational provider could translate
/// it, so it is also run on real PostgreSQL (opt-in locally, runs in CI).
/// </summary>
public sealed class AwaySummaryPostgresTests
{
    [PostgresFact]
    public async Task EmptiedShops_AreFoundOnPostgres()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!)
        {
            Database = $"away_{Guid.NewGuid():N}",
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync();
            var seed = Options.Create(new SeedDataOptions
            {
                AdminEmail = "admin@away-test.local", AdminDisplayName = "Away Test Admin", AdminPassword = "TestPassword123!",
            });
            await new AppDbInitializer(db, seed, TestHelpers.CreateFallbackNbsService()).InitializeAsync();

            var player = new Player { Id = Guid.NewGuid(), Email = "away@test.com", DisplayName = "Away", PasswordHash = "hash" };
            var company = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Away Co" };
            var city = await db.Cities.OrderBy(c => c.Name).FirstAsync();
            var product = await db.ProductTypes.OrderBy(p => p.Name).FirstAsync();
            var shop = new Building
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.SalesShop, Name = "Emptied",
                BuiltAtUtc = DateTime.UtcNow,
            };
            var unit = new BuildingUnit { Id = Guid.NewGuid(), BuildingId = shop.Id, UnitType = UnitType.PublicSales, ProductTypeId = product.Id };
            db.AddRange(player, company, shop, unit);
            db.PublicSalesRecords.Add(new PublicSalesRecord
            {
                Id = Guid.NewGuid(), BuildingUnitId = unit.Id, BuildingId = shop.Id, CompanyId = company.Id, CityId = city.Id,
                ProductTypeId = product.Id, Tick = 80, QuantitySold = 5m,
            });
            await db.SaveChangesAsync();

            var shops = await Query.GetShopsEmptiedSinceAsync(db, player.Id, 60, 100, CancellationToken.None);

            Assert.Equal(shop.Id, Assert.Single(shops).BuildingId);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
