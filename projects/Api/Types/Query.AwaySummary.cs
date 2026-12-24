using Api.Data;
using Api.Data.Entities;
using Api.Engine.Campaign;
using Api.Security;
using Api.Utilities;
using HotChocolate.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Api.Types;

public sealed partial class Query
{
    /// <summary>
    /// Revenue, running costs, loan payments and emptied shops of the signed-in player's own companies since <paramref name="sinceTick"/> (#602).
    /// Auth decision: [Authorize], always the caller's own ledger and shops (no company or player argument, so there is no foreign-owner case).
    /// The tick is only a window start supplied by the client; it is clamped to [now - 30 days, now] and cannot reach other
    /// players' data. Read-only.
    /// </summary>
    [Authorize]
    public async Task<AwaySummaryResult> GetAwaySummary(
        long sinceTick,
        [Service] AppDbContext db,
        [Service] IHttpContextAccessor httpContextAccessor)
    {
        var userId = httpContextAccessor.HttpContext!.User.GetRequiredUserId();
        var ct = httpContextAccessor.HttpContext.RequestAborted;

        var currentTick = await db.GameStates.AsNoTracking().Select(state => state.CurrentTick).FirstOrDefaultDeterministicAsync(ct);
        var fromTick = AwaySummaryCalculator.ClampSinceTick(sinceTick, currentTick);

        var entries = await db.LedgerEntries
            .AsNoTracking()
            .Where(entry => entry.Company.PlayerId == userId
                && entry.RecordedAtTick > fromTick
                && entry.RecordedAtTick <= currentTick
                && AwaySummaryCalculator.RelevantCategories.Contains(entry.Category))
            .Select(entry => new { entry.Category, entry.Amount, CurrencyCode = entry.BankAccount != null ? entry.BankAccount.CurrencyCode : "USD" })
            .ToListAsync(ct);

        var eurRates = await FxRateHelper.BuildEurRatesLookupAsync(db, entries.Select(entry => entry.CurrencyCode).Append("USD"));
        var totals = AwaySummaryCalculator.Summarize(
            entries.Select(entry => new AwayLedgerRow(entry.Category, FxRateHelper.ConvertToUsd(entry.Amount, entry.CurrencyCode, eurRates))));

        return new AwaySummaryResult
        {
            SinceTick = fromTick,
            CurrentTick = currentTick,
            TicksAway = currentTick - fromTick,
            RevenueUsd = decimal.Round(totals.RevenueUsd, 2),
            CostsUsd = decimal.Round(totals.CostsUsd, 2),
            NetUsd = decimal.Round(totals.NetUsd, 2),
            LoanPaymentsCount = totals.LoanPaymentsCount,
            EmptyShops = await GetShopsEmptiedSinceAsync(db, userId, fromTick, currentTick, ct),
        };
    }

    /// <summary>
    /// A sales unit ran out of an item during the absence when it sold at least one unit of it after
    /// <paramref name="fromTick"/>, has less than one unit left and none has arrived lately. One unit is the line because
    /// sales take a share of what is left and never reach exactly zero; a unit that was already empty at departure cannot
    /// have sold that much since, and one that received a unit or more in the last few ticks is still supplied. Sales made for a previous
    /// owner do not count, and a unit configured for an item is judged on that item only.
    /// </summary>
    internal static async Task<List<AwayEmptyShop>> GetShopsEmptiedSinceAsync(
        AppDbContext db, Guid userId, long fromTick, long currentTick, CancellationToken ct)
    {
        const int supplyLookbackTicks = 3;
        var ownUnits = db.BuildingUnits.Where(unit => unit.UnitType == UnitType.PublicSales
            && unit.Building.Company.PlayerId == userId
            && unit.Building.DestroyedAtUtc == null);

        // What each unit sold, item by item: an unconfigured unit can carry several.
        var sold = await db.PublicSalesRecords
            .AsNoTracking()
            .Where(sale => sale.Tick > fromTick && sale.Company.PlayerId == userId)
            .Join(ownUnits, sale => sale.BuildingUnitId, unit => unit.Id, (sale, unit) => new { sale, unit })
            .Where(row => (row.unit.ProductTypeId == null || row.sale.ProductTypeId == row.unit.ProductTypeId)
                && (row.unit.ResourceTypeId == null || row.sale.ResourceTypeId == row.unit.ResourceTypeId))
            .GroupBy(row => new
            {
                row.unit.Id, row.unit.BuildingId, row.unit.Building.Name, row.sale.ProductTypeId, row.sale.ResourceTypeId,
            })
            .Select(group => new { group.Key, Quantity = group.Sum(row => row.sale.QuantitySold) })
            .ToListAsync(ct);

        var sellers = sold.Where(item => item.Quantity >= 1m).Select(item => item.Key).ToList();
        if (sellers.Count == 0)
        {
            return [];
        }

        var unitIds = sellers.Select(seller => seller.Id).Distinct().ToList();
        var stocks = await db.Inventories
            .AsNoTracking()
            .Where(stock => stock.BuildingUnitId != null && unitIds.Contains(stock.BuildingUnitId.Value))
            .Select(stock => new { UnitId = stock.BuildingUnitId!.Value, stock.ProductTypeId, stock.ResourceTypeId, stock.Quantity })
            .ToListAsync(ct);
        var supplied = (await db.BuildingUnitResourceHistories
                .AsNoTracking()
                .Where(history => unitIds.Contains(history.BuildingUnitId)
                    && history.Tick > currentTick - supplyLookbackTicks && history.InflowQuantity > 0m)
                .Select(history => new { history.BuildingUnitId, history.ProductTypeId, history.ResourceTypeId, history.InflowQuantity })
                .ToListAsync(ct))
            .GroupBy(history => (history.BuildingUnitId, history.ProductTypeId, history.ResourceTypeId))
            .Where(group => group.Sum(history => history.InflowQuantity) >= 1m) // a trickle does not keep a shelf filled
            .Select(group => group.Key)
            .ToHashSet();
        var left = stocks
            .GroupBy(stock => (stock.UnitId, stock.ProductTypeId, stock.ResourceTypeId))
            .ToDictionary(group => group.Key, group => group.Sum(stock => stock.Quantity));

        return sellers
            .Where(seller => left.GetValueOrDefault((seller.Id, seller.ProductTypeId, seller.ResourceTypeId)) < 1m
                && !supplied.Contains((seller.Id, seller.ProductTypeId, seller.ResourceTypeId)))
            .Select(seller => (seller.BuildingId, seller.Name))
            .Distinct()
            .OrderBy(shop => shop.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(shop => shop.BuildingId)
            .Select(shop => new AwayEmptyShop { BuildingId = shop.BuildingId, BuildingName = shop.Name })
            .ToList();
    }
}
