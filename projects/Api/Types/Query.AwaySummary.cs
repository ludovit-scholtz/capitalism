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
            EmptyShops = await GetShopsEmptiedSinceAsync(db, userId, fromTick, ct),
        };
    }

    /// <summary>
    /// A sales unit that sold its current item after <paramref name="fromTick"/> and has less than one unit of it left ran
    /// out during the absence; one that was already empty when the player left sold nothing since, so it is not listed.
    /// Stock is compared against one unit because sales take a share of what is left and never reach exactly zero.
    /// Sales made for a previous owner of the building do not count.
    /// </summary>
    private static async Task<List<AwayEmptyShop>> GetShopsEmptiedSinceAsync(AppDbContext db, Guid userId, long fromTick, CancellationToken ct)
    {
        var shops = await db.BuildingUnits
            .AsNoTracking()
            .Where(unit => unit.UnitType == UnitType.PublicSales
                && unit.Building.Company.PlayerId == userId
                && unit.Building.DestroyedAtUtc == null
                && db.PublicSalesRecords.Any(sale => sale.BuildingUnitId == unit.Id && sale.Tick > fromTick && sale.QuantitySold > 0m
                    && sale.Company.PlayerId == userId
                    && sale.ProductTypeId == unit.ProductTypeId && sale.ResourceTypeId == unit.ResourceTypeId)
                && (db.Inventories
                    .Where(stock => stock.BuildingUnitId == unit.Id
                        && stock.ProductTypeId == unit.ProductTypeId && stock.ResourceTypeId == unit.ResourceTypeId)
                    .Sum(stock => (decimal?)stock.Quantity) ?? 0m) < 1m)
            .Select(unit => new { unit.BuildingId, unit.Building.Name })
            .Distinct()
            .ToListAsync(ct);

        return shops
            .OrderBy(shop => shop.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(shop => shop.BuildingId)
            .Select(shop => new AwayEmptyShop { BuildingId = shop.BuildingId, BuildingName = shop.Name })
            .ToList();
    }
}
