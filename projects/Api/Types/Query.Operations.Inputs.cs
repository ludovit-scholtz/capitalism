using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Query
{
    /// <summary>
    /// The manufacturing units that hold enough of every ingredient for one batch, counting their own stock and that of
    /// the units linked into them, as the tick does. A remainder smaller than a batch is as good as nothing.
    /// </summary>
    private static async Task<HashSet<Guid>> LoadUnitsWithABatchOfInputsAsync(AppDbContext db, List<BuildingUnit> units)
    {
        var factories = units.Where(u => u.UnitType == UnitType.Manufacturing && u.ProductTypeId.HasValue).ToList();
        if (factories.Count == 0)
        {
            return [];
        }

        var unitIds = units.Select(u => u.Id).ToList();
        var stock = (await db.Inventories
                .AsNoTracking()
                .Where(i => i.BuildingUnitId.HasValue && unitIds.Contains(i.BuildingUnitId!.Value))
                .Select(i => new { UnitId = i.BuildingUnitId!.Value, i.ResourceTypeId, i.ProductTypeId, i.Quantity })
                .ToListAsync())
            .ToLookup(i => i.UnitId);
        var productIds = factories.Select(u => u.ProductTypeId!.Value).Distinct().ToList();
        var recipes = (await db.ProductRecipes
                .AsNoTracking()
                .Where(r => productIds.Contains(r.ProductTypeId))
                .ToListAsync())
            .ToLookup(r => r.ProductTypeId);
        var byPosition = units.GroupBy(u => (u.GridX, u.GridY)).ToDictionary(g => g.Key, g => g.First());

        var ready = new HashSet<Guid>();
        foreach (var factory in factories)
        {
            var productId = factory.ProductTypeId!.Value;
            // The factory's own finished goods are not an input to it.
            var held = stock[factory.Id]
                .Where(i => !(i.ProductTypeId == productId && i.ResourceTypeId is null))
                .Concat(UnitLinks.Incoming(factory, byPosition).SelectMany(linked => stock[linked.Id]))
                .ToList();

            if (recipes[productId].All(recipe =>
            {
                var ingredientId = recipe.ResourceTypeId ?? recipe.InputProductTypeId;
                return ingredientId is null
                    || held.Where(i => (i.ResourceTypeId ?? i.ProductTypeId) == ingredientId).Sum(i => i.Quantity) >= recipe.Quantity;
            }))
            {
                ready.Add(factory.Id);
            }
        }

        return ready;
    }
}
