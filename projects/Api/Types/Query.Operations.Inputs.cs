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
    private static async Task<HashSet<Guid>> LoadUnitsWithABatchOfInputsAsync(
        AppDbContext db, List<BuildingUnit> units, HashSet<(int, int)> underUpgrade)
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
                .Select(i => new { i.Id, UnitId = i.BuildingUnitId!.Value, i.ResourceTypeId, i.ProductTypeId, i.Quantity })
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
        // Stock that two factories can both reach makes one batch, not two: what one is credited with is taken away.
        var left = stock.SelectMany(rows => rows).ToDictionary(row => row, row => row.Quantity);
        foreach (var factory in factories.OrderBy(u => u.GridY).ThenBy(u => u.GridX))
        {
            var productId = factory.ProductTypeId!.Value;
            // The factory's own finished goods are not an input to it.
            var held = stock[factory.Id]
                .Where(i => !(i.ProductTypeId == productId && i.ResourceTypeId is null))
                .Concat(UnitLinks.Incoming(factory, byPosition).SelectMany(linked => stock[linked.Id]))
                .ToList();
            var ingredients = recipes[productId]
                .Select(r => (Id: r.ResourceTypeId ?? r.InputProductTypeId, r.Quantity))
                .Where(r => r.Id.HasValue)
                .ToList();

            // A product without a recipe is never made.
            if (!recipes[productId].Any()
                || !ingredients.All(r => held.Where(i => (i.ResourceTypeId ?? i.ProductTypeId) == r.Id).Sum(i => left[i]) >= r.Quantity))
            {
                continue;
            }

            ready.Add(factory.Id);

            // A factory with no room for output, or being upgraded, takes nothing, so it leaves the batch to the next.
            var capacity = GetUnitInventoryCapacity(factory);
            if (underUpgrade.Contains((factory.GridX, factory.GridY))
                || (capacity > 0m && stock[factory.Id].Sum(i => i.Quantity) / capacity >= 0.98m))
            {
                continue;
            }

            foreach (var (id, quantity) in ingredients)
            {
                var needed = quantity;
                foreach (var row in held.Where(i => (i.ResourceTypeId ?? i.ProductTypeId) == id))
                {
                    var used = Math.Min(needed, left[row]);
                    left[row] -= used;
                    needed -= used;
                }
            }
        }

        return ready;
    }
}
