using Api.Configuration;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Api.Tests;

/// <summary>
/// A queued configuration removes units inside the tick. A reference that blocked the removal would fail the whole tick, every
/// tick, which EF InMemory cannot show, so it is checked on real PostgreSQL (opt-in locally, runs in CI).
/// </summary>
public sealed class UnitRemovalPostgresTests
{
    [PostgresFact]
    public async Task AUnitASupplyContractShipsFrom_CanBeRemoved_AndTheContractStays()
    {
        var builder = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!)
        {
            Database = $"unitremoval_{Guid.NewGuid():N}",
        };
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(builder.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        try
        {
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync();
            var seed = Options.Create(new SeedDataOptions
            {
                AdminEmail = "admin@unit-removal.local", AdminDisplayName = "Unit Removal Admin", AdminPassword = "TestPassword123!",
            });
            await new AppDbInitializer(db, seed, TestHelpers.CreateFallbackNbsService()).InitializeAsync();

            var player = new Player { Id = Guid.NewGuid(), Email = "unit@test.com", DisplayName = "Unit", PasswordHash = "hash" };
            var seller = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Seller" };
            var buyer = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Buyer" };
            var city = await db.Cities.OrderBy(c => c.Name).FirstAsync();
            var building = new Building { Id = Guid.NewGuid(), CompanyId = seller.Id, CityId = city.Id, Type = BuildingType.Factory, Name = "Plant" };
            var unit = new BuildingUnit { Id = Guid.NewGuid(), BuildingId = building.Id, UnitType = UnitType.B2BSales, Level = 1 };
            var contract = new SupplyContract
            {
                Id = Guid.NewGuid(), SellerCompanyId = seller.Id, BuyerCompanyId = buyer.Id, SellerBuildingUnitId = unit.Id,
                ResourceTypeId = (await db.ResourceTypes.OrderBy(r => r.Name).FirstAsync()).Id, QuantityPerTick = 1m, PricePerUnit = 1m,
                DurationTicks = 1, RemainingTicks = 1, CurrencyCode = city.CurrencyCode, Status = SupplyContractStatus.Cancelled,
            };
            db.AddRange(player, seller, buyer, building, unit, contract);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();

            db.BuildingUnits.Remove(await db.BuildingUnits.SingleAsync(u => u.Id == unit.Id));
            await db.SaveChangesAsync();

            Assert.Equal(unit.Id, (await db.SupplyContracts.AsNoTracking().SingleAsync(c => c.Id == contract.Id)).SellerBuildingUnitId);
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
