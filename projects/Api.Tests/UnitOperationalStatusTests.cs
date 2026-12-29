using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Api.Tests;

/// <summary>The dashboard advisor reads these idle times, so they must reach its thresholds (up to 24 ticks).</summary>
public sealed class UnitOperationalStatusTests
{
    [Fact]
    public async Task SoldOutShopAndStarvedFactory_ReportHowLongTheyHaveBeenIdle()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var register = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = "idle@example.com", displayName = "Idle", password = "TestPass123!" } });
        var payload = register.GetProperty("data").GetProperty("register");
        var token = payload.GetProperty("token").GetString()!;
        var playerId = payload.GetProperty("player").GetProperty("id").GetGuid();

        Guid buildingId, shelfId, trickleId, factoryId, neverId, marketingId, slowId, newId, restockedId, starvedShelfId, toppedUpId, busyId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.GameStates.SingleAsync()).CurrentTick = 100;
            var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");
            var product = await db.ProductTypes.OrderBy(p => p.Name).FirstAsync();
            var company = new Company { Id = Guid.NewGuid(), PlayerId = playerId, Name = "Idle Co", FoundedAtUtc = DateTime.UtcNow };
            var building = new Building
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.SalesShop, Name = "Idle Shop",
                BuiltAtUtc = DateTime.UtcNow,
            };
            BuildingUnit Unit(string type, int x, Guid? productId) => new()
            {
                Id = Guid.NewGuid(), BuildingId = building.Id, UnitType = type, GridX = x, ProductTypeId = productId, Level = 1,
                ConfiguredAtTick = 1,
            };
            var shelf = Unit(UnitType.PublicSales, 0, product.Id);
            var trickle = Unit(UnitType.PublicSales, 1, product.Id);
            var starved = Unit(UnitType.Manufacturing, 2, product.Id);
            var never = Unit(UnitType.PublicSales, 3, product.Id);
            var marketing = Unit(UnitType.Marketing, 0, null);
            marketing.GridY = 1;
            var slow = Unit(UnitType.PublicSales, 1, product.Id);
            slow.GridY = 1;
            var justPlaced = Unit(UnitType.PublicSales, 2, product.Id);
            justPlaced.GridY = 1;
            justPlaced.ConfiguredAtTick = 0; // dated on save
            var restocked = Unit(UnitType.PublicSales, 3, product.Id);
            restocked.GridY = 1;
            var starvedShelf = Unit(UnitType.PublicSales, 0, product.Id);
            starvedShelf.GridY = 2;
            var toppedUp = Unit(UnitType.PublicSales, 1, product.Id);
            toppedUp.GridY = 2;
            var busy = Unit(UnitType.Manufacturing, 2, product.Id);
            busy.GridY = 2;
            db.Add(busy);
            busyId = busy.Id;
            db.AddRange(company, building, shelf, trickle, starved, never, marketing, slow, restocked, starvedShelf, toppedUp);
            db.Add(new Inventory { Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = toppedUp.Id, ProductTypeId = product.Id, Quantity = 100m });
            // Empty for thirty ticks, restocked this tick after sales had run.
            db.Add(new Inventory { Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = restocked.Id, ProductTypeId = product.Id, Quantity = 20m });
            // Stock left below one unit, still selling tiny amounts every tick.
            db.Add(new Inventory { Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = shelf.Id, ProductTypeId = product.Id, Quantity = 0.3m });
            db.Add(new Inventory { Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = trickle.Id, ProductTypeId = product.Id, Quantity = 50m });
            void Moved(BuildingUnit unit, long tick, decimal inflow = 0m, decimal outflow = 0m, decimal consumed = 0m, decimal produced = 0m) =>
                db.BuildingUnitResourceHistories.Add(new BuildingUnitResourceHistory
                {
                    Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = unit.Id, ProductTypeId = product.Id, Tick = tick,
                    InflowQuantity = inflow, OutflowQuantity = outflow, ConsumedQuantity = consumed, ProducedQuantity = produced,
                });
            Moved(shelf, 80, outflow: 5m);
            for (var tick = 81; tick <= 100; tick++) Moved(shelf, tick, outflow: 0.01m);
            Moved(trickle, 100, outflow: 0.2m);
            Moved(starved, 70, consumed: 4m);
            Moved(busy, 90, produced: 1m);
            Moved(busy, 99, inflow: 0.01m);
            // Slivers far below a batch keep arriving; they are not work.
            for (var tick = 81; tick <= 100; tick++) Moved(starved, tick, inflow: 0.01m);
            // Sold 0.8 a tick until the shelf fell below one unit just now.
            Moved(slow, 99, outflow: 0.8m);
            Moved(slow, 100, outflow: 0.8m);
            Moved(restocked, 70, outflow: 5m);
            Moved(restocked, 100, inflow: 20m);
            // Unsold for forty ticks; a delivery onto the stock does not change that.
            Moved(toppedUp, 60, outflow: 1m);
            Moved(toppedUp, 98, inflow: 10m);
            // Fed a trickle that sells as it arrives.
            for (var tick = 81; tick <= 100; tick++) Moved(starvedShelf, tick, inflow: 0.15m, outflow: 0.15m);
            db.PublicSalesRecords.Add(new PublicSalesRecord
            {
                Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = starvedShelf.Id, CompanyId = company.Id,
                CityId = city.Id, ProductTypeId = product.Id, Tick = 100, QuantitySold = 0.15m,
            });
            await db.SaveChangesAsync();
            (await db.GameStates.SingleAsync()).CurrentTick = 97;
            db.Add(justPlaced);
            await db.SaveChangesAsync();
            (await db.GameStates.SingleAsync()).CurrentTick = 100;
            await db.SaveChangesAsync();
            (buildingId, shelfId, trickleId, factoryId, neverId) = (building.Id, shelf.Id, trickle.Id, starved.Id, never.Id);
            (marketingId, slowId, newId) = (marketing.Id, slow.Id, justPlaced.Id);
            (restockedId, starvedShelfId, toppedUpId) = (restocked.Id, starvedShelf.Id, toppedUp.Id);
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "query($id: UUID!) { buildingUnitOperationalStatuses(buildingId: $id) { buildingUnitId blockedCode idleTicks } }",
            new { id = buildingId },
            token);

        var statuses = result.GetProperty("data").GetProperty("buildingUnitOperationalStatuses").EnumerateArray()
            .ToDictionary(s => s.GetProperty("buildingUnitId").GetGuid(),
                s => (Code: s.GetProperty("blockedCode").GetString(), Idle: s.GetProperty("idleTicks").GetInt32()));
        Assert.Equal(("NO_INVENTORY", 20), statuses[shelfId]);
        Assert.Equal(0, statuses[trickleId].Idle); // a slow shop with stock is not idle
        Assert.Equal(("NO_INPUTS", 30), statuses[factoryId]);
        Assert.Equal(("NO_INPUTS", 10), statuses[busyId]); // idle since it last produced
        Assert.Equal(("NO_INVENTORY", 48), statuses[neverId]);
        Assert.Equal(1, statuses[slowId].Idle); // slow sales count until the last whole unit is gone
        Assert.Equal(("NO_INVENTORY", 3), statuses[newId]); // not two days old
        Assert.Equal(("NO_DEMAND", 0), statuses[restockedId]); // the empty spell is not a lack of demand
        Assert.Equal((null, 0), statuses[starvedShelfId]); // sells what arrives, so not out of stock
        Assert.Equal(("NO_DEMAND", 40), statuses[toppedUpId]);

        // While the building is suspended, nothing has been idle for a reason the player could act on.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Buildings.SingleAsync(b => b.Id == buildingId)).IsSuspendedForFunds = true;
            await db.SaveChangesAsync();
        }

        var halted = await TestHelpers.ExecuteGraphQlAsync(
            client, "query($id: UUID!) { buildingUnitOperationalStatuses(buildingId: $id) { idleTicks } }", new { id = buildingId }, token);
        Assert.All(halted.GetProperty("data").GetProperty("buildingUnitOperationalStatuses").EnumerateArray(),
            s => Assert.InRange(s.GetProperty("idleTicks").GetInt32(), 0, 5));

        // A unit whose idle clock restarted at tick 92 is idle only since then.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var building = await db.Buildings.SingleAsync(b => b.Id == buildingId);
            building.IsSuspendedForFunds = false;
            (await db.BuildingUnits.SingleAsync(u => u.Id == neverId)).ConfiguredAtTick = 92;
            await db.SaveChangesAsync();
        }

        var resumed = await TestHelpers.ExecuteGraphQlAsync(
            client, "query($id: UUID!) { buildingUnitOperationalStatuses(buildingId: $id) { buildingUnitId idleTicks } }", new { id = buildingId }, token);
        Assert.Equal(8, resumed.GetProperty("data").GetProperty("buildingUnitOperationalStatuses").EnumerateArray()
            .Single(s => s.GetProperty("buildingUnitId").GetGuid() == neverId).GetProperty("idleTicks").GetInt32());

        // The tick notes a stopped building (no account to pay from) and restarts its units' clocks once it runs again.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var processor = new TickProcessor(db, scope.ServiceProvider.GetServices<ITickPhase>(), NullLogger<TickProcessor>.Instance);
            await processor.ProcessTickAsync();
            var building = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == buildingId);
            Assert.True(building.IsSuspendedForFunds);
            Assert.Equal(101, building.StoppedSinceTick);

            var account = new BankAccount
            {
                Id = Guid.NewGuid(), CompanyId = building.CompanyId, CurrencyCode = "EUR", Balance = 1_000_000m,
                AccountNumber = "3333333333333333", CreatedAtUtc = DateTime.UtcNow,
            };
            db.BankAccounts.Add(account);
            var stopped = await db.Buildings.SingleAsync(b => b.Id == buildingId);
            (stopped.BankAccountId, stopped.StoppedSinceTick) = (account.Id, 90); // stopped long enough to matter
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            await processor.ProcessTickAsync();

            Assert.Null((await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == buildingId)).StoppedSinceTick);
            var units = await db.BuildingUnits.AsNoTracking().Where(u => u.BuildingId == buildingId).ToListAsync();
            Assert.All(units, u => Assert.Equal(102, u.ConfiguredAtTick));
        }
        Assert.Equal(5, statuses[marketingId].Idle); // it moves no resources, which is not a problem
    }
}
