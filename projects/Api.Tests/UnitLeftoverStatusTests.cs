using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>A remainder too small to use must not hide that a unit has run out.</summary>
public sealed class UnitLeftoverStatusTests
{
    [Fact]
    public async Task LeftoversSmallerThanABatch_ReadAsMissing_AndLinkedInputsCount()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var register = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = "leftover@example.com", displayName = "Left", password = "TestPass123!" } });
        var payload = register.GetProperty("data").GetProperty("register");
        var token = payload.GetProperty("token").GetString()!;
        var playerId = payload.GetProperty("player").GetProperty("id").GetGuid();

        Guid buildingId, scrapsId, fedByLinkId, sharedId, sellerId, unsoldId, crumbsId, pausedId, onceId, sparseId, periodicId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");
            var recipe = await db.ProductRecipes.Where(r => r.ResourceTypeId != null)
                .OrderBy(r => r.ProductTypeId).FirstAsync();
            var ingredients = await db.ProductRecipes.Where(r => r.ProductTypeId == recipe.ProductTypeId).ToListAsync();
            var company = new Company { Id = Guid.NewGuid(), PlayerId = playerId, Name = "Left Co", FoundedAtUtc = DateTime.UtcNow };
            var building = new Building
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.Factory, Name = "Plant",
                BuiltAtUtc = DateTime.UtcNow,
            };
            BuildingUnit Unit(string type, int x, int y, Guid? productId = null) => new()
            {
                Id = Guid.NewGuid(), BuildingId = building.Id, UnitType = type, GridX = x, GridY = y, ProductTypeId = productId, Level = 1,
            };
            var scraps = Unit(UnitType.Manufacturing, 0, 0, recipe.ProductTypeId);
            var fedByLink = Unit(UnitType.Manufacturing, 1, 2, recipe.ProductTypeId);
            var storage = Unit(UnitType.Storage, 0, 2);
            storage.LinkRight = true;
            var seller = Unit(UnitType.B2BSales, 3, 3, recipe.ProductTypeId);
            // Reaches the same single batch in the storage as the factory above it.
            var shared = Unit(UnitType.Manufacturing, 0, 3, recipe.ProductTypeId);
            storage.LinkDown = true;
            var unsold = Unit(UnitType.PublicSales, 3, 0, recipe.ProductTypeId);
            var crumbs = Unit(UnitType.PublicSales, 3, 1, recipe.ProductTypeId);
            db.AddRange(company, building, scraps, fedByLink, shared, storage, seller, unsold, crumbs);
            const long tick = 100;
            (await db.GameStates.SingleAsync()).CurrentTick = tick;
            // Fed a steady trickle that stopped six ticks ago.
            var paused = Unit(UnitType.PublicSales, 3, 2, recipe.ProductTypeId);
            paused.ConfiguredAtTick = 1;
            db.Add(paused);
            // One delivery, sold the tick after, as sales run before deliveries.
            var once = Unit(UnitType.PublicSales, 3, 4, recipe.ProductTypeId);
            once.ConfiguredAtTick = 1;
            db.Add(once);
            foreach (var (at, inflow, outflow) in new[] { (tick - 10, 0.5m, 0m), (tick - 9, 0m, 0.5m) })
            {
                db.BuildingUnitResourceHistories.Add(new BuildingUnitResourceHistory
                {
                    Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = once.Id, ProductTypeId = recipe.ProductTypeId,
                    Tick = at, InflowQuantity = inflow, OutflowQuantity = outflow,
                });
            }

            // A sliver every ten ticks is not supply: the shelf has been out of stock all along.
            var sparse = Unit(UnitType.PublicSales, 3, 5, recipe.ProductTypeId);
            sparse.ConfiguredAtTick = 1;
            db.Add(sparse);
            foreach (var at in new[] { tick - 23, tick - 13, tick - 3 })
            {
                db.BuildingUnitResourceHistories.AddRange(new[] { (at, 0.1m, 0m), (at + 1, 0m, 0.1m) }.Select(move => new BuildingUnitResourceHistory
                {
                    Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = sparse.Id, ProductTypeId = recipe.ProductTypeId,
                    Tick = move.Item1, InflowQuantity = move.Item2, OutflowQuantity = move.Item3,
                }));
            }

            // A delivery exactly every five ticks, each sold the tick after, is supply.
            var periodic = Unit(UnitType.PublicSales, 3, 6, recipe.ProductTypeId);
            db.Add(periodic);
            foreach (var (at, inflow, outflow) in new[] { (tick - 10, 0.2m, 0m), (tick - 9, 0m, 0.2m), (tick - 5, 0.2m, 0m), (tick - 4, 0m, 0.2m), (tick, 0.2m, 0m) })
            {
                db.BuildingUnitResourceHistories.Add(new BuildingUnitResourceHistory
                {
                    Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = periodic.Id, ProductTypeId = recipe.ProductTypeId,
                    Tick = at, InflowQuantity = inflow, OutflowQuantity = outflow,
                });
            }

            db.PublicSalesRecords.Add(new PublicSalesRecord
            {
                Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = periodic.Id, CompanyId = company.Id,
                CityId = city.Id, ProductTypeId = recipe.ProductTypeId, Tick = tick - 4, QuantitySold = 0.2m,
            });

            // Each delivery alone is below the trickle threshold; together they are not.
            for (var earlier = tick - 15; earlier <= tick - 6; earlier++)
            {
                db.BuildingUnitResourceHistories.Add(new BuildingUnitResourceHistory
                {
                    Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = paused.Id, ProductTypeId = recipe.ProductTypeId,
                    Tick = earlier, InflowQuantity = 0.05m, OutflowQuantity = 0.05m,
                });
            }
            void Delivered(BuildingUnit unit, decimal quantity) => db.BuildingUnitResourceHistories.Add(new BuildingUnitResourceHistory
            {
                Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = unit.Id, ProductTypeId = recipe.ProductTypeId,
                Tick = tick, InflowQuantity = quantity,
            });
            // A delivery nobody buys, and a sliver too small to call supply.
            Delivered(unsold, 0.5m);
            Delivered(crumbs, 0.001m);
            db.PublicSalesRecords.Add(new PublicSalesRecord
            {
                Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = crumbs.Id, CompanyId = company.Id,
                CityId = city.Id, ProductTypeId = recipe.ProductTypeId, Tick = tick, QuantitySold = 0.001m,
            });
            foreach (var ingredient in ingredients)
            {
                void Stock(BuildingUnit unit, decimal quantity) => db.Inventories.Add(new Inventory
                {
                    Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = unit.Id,
                    ResourceTypeId = ingredient.ResourceTypeId, ProductTypeId = ingredient.InputProductTypeId, Quantity = quantity,
                });
                Stock(scraps, ingredient.Quantity / 2m);
                Stock(storage, ingredient.Quantity);
            }

            db.Inventories.Add(new Inventory
            {
                Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = seller.Id, ProductTypeId = recipe.ProductTypeId,
                Quantity = 0.4m,
            });
            await db.SaveChangesAsync();
            (buildingId, scrapsId, fedByLinkId, sellerId) = (building.Id, scraps.Id, fedByLink.Id, seller.Id);
            (sharedId, unsoldId, crumbsId, pausedId) = (shared.Id, unsold.Id, crumbs.Id, paused.Id);
            onceId = once.Id;
            sparseId = sparse.Id;
            periodicId = periodic.Id;
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "query($id: UUID!) { buildingUnitOperationalStatuses(buildingId: $id) { buildingUnitId blockedCode idleTicks } }",
            new { id = buildingId },
            token);
        var codes = result.GetProperty("data").GetProperty("buildingUnitOperationalStatuses").EnumerateArray()
            .ToDictionary(s => s.GetProperty("buildingUnitId").GetGuid(), s => s.GetProperty("blockedCode").GetString());

        Assert.Equal("NO_INPUTS", codes[scrapsId]);
        Assert.Null(codes[fedByLinkId]);
        Assert.Equal("NO_INVENTORY", codes[sellerId]);
        Assert.Equal("NO_INPUTS", codes[sharedId]);
        Assert.Equal("NO_INVENTORY", codes[unsoldId]);
        Assert.Equal("NO_INVENTORY", codes[crumbsId]);
        Assert.Null(codes[periodicId]);
        Assert.Equal("NO_INVENTORY", codes[sparseId]); // even just after one of its slivers
        Assert.Equal(6, result.GetProperty("data").GetProperty("buildingUnitOperationalStatuses").EnumerateArray()
            .Single(s => s.GetProperty("buildingUnitId").GetGuid() == pausedId).GetProperty("idleTicks").GetInt32());
        Assert.Equal(10, result.GetProperty("data").GetProperty("buildingUnitOperationalStatuses").EnumerateArray()
            .Single(s => s.GetProperty("buildingUnitId").GetGuid() == onceId).GetProperty("idleTicks").GetInt32());
        Assert.Equal(48, result.GetProperty("data").GetProperty("buildingUnitOperationalStatuses").EnumerateArray()
            .Single(s => s.GetProperty("buildingUnitId").GetGuid() == sparseId).GetProperty("idleTicks").GetInt32());
    }
}
