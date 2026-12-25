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
        AppDbContext db, Building building, List<BuildingUnit> units, HashSet<(int, int)> underUpgrade, bool stopped)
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
        var outputPerBatch = await db.ProductTypes
            .AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.OutputQuantity);
        var power = TickContext.GetPowerEfficiency(building);
        var staffing = Math.Clamp(building.StaffingFactor, 0m, 1m);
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

            // A stopped building consumes nothing.
            if (stopped || underUpgrade.Contains((factory.GridX, factory.GridY)))
            {
                continue;
            }

            // It takes as many batches as the tick would let it: by level, power, staff and room for the output.
            var powered = (int)Math.Floor(GameConstants.ManufacturingBatches(factory.Level) * power);
            // What the tick takes at the least; a thinly staffed unit still usually runs one (the tick rounds by chance).
            var batches = powered > 0 && staffing > 0m ? Math.Max(1, (int)Math.Floor(powered * staffing)) : 0;
            var space = GetUnitInventoryCapacity(factory) - stock[factory.Id].Sum(i => i.Quantity);
            var output = outputPerBatch.GetValueOrDefault(productId);
            if (output > 0m)
            {
                batches = Math.Min(batches, (int)Math.Floor(Math.Max(0m, space) / output));
            }

            foreach (var (id, quantity) in ingredients)
            {
                if (quantity > 0m)
                {
                    batches = Math.Min(batches, (int)Math.Floor(held.Where(i => (i.ResourceTypeId ?? i.ProductTypeId) == id).Sum(i => left[i]) / quantity));
                }
            }

            foreach (var (id, quantity) in ingredients)
            {
                var needed = quantity * Math.Max(0, batches);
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
