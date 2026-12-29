using System.Diagnostics;
using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Api.Engine;

/// <summary>
/// Orchestrates a single game tick: loads all data, runs each <see cref="ITickPhase"/>
/// in order, then persists changes in a single SaveChanges call. Stock orders are matched and saved after that.
/// Designed to handle 20 000 buildings / 500 000 units in under one second.
/// </summary>
public sealed partial class TickProcessor(
    AppDbContext db,
    IEnumerable<ITickPhase> phases,
    ILogger<TickProcessor> logger,
    TickTimingRecorder? timingRecorder = null,
    TickTimingStore? timingStore = null,
    bool trackBuildingUnits = false)
{
    /// <summary>Timing entry for loading the tick context from the database (reported next to the phases).</summary>
    public const string ContextLoadEntryName = "(context load)";

    /// <summary>Timing entry for persisting the tick's changes (reported next to the phases).</summary>
    public const string SaveEntryName = "(save changes)";

    /// <summary>True for the context-load/save entries, which are costs of the tick but not phases with a phase budget.</summary>
    public static bool IsInfrastructureEntry(string name) => name is ContextLoadEntryName or SaveEntryName;

    private readonly IReadOnlyList<ITickPhase> orderedPhases = phases.OrderBy(p => p.Order).ToList();

    /// <summary>
    /// Exposed for unit tests: builds and returns the TickContext for the current game state
    /// without advancing the tick counter or running any phases.
    /// </summary>
    internal async Task<TickContext> BuildContextForTestAsync(CancellationToken ct = default)
    {
        var gameState = await db.GameStates.FirstOrDefaultDeterministicAsync(ct);
        if (gameState is null)
            throw new InvalidOperationException("No game state found.");
        return await BuildContextAsync(gameState, ct);
    }

    /// <summary>
    /// Advances the game by one tick and returns the configured interval in seconds
    /// so the hosted service knows how long to wait before the next tick.
    /// </summary>
    public async Task<int> ProcessTickAsync(CancellationToken ct = default)
    {
        // Both gates are held until the tick is saved and its stock orders are matched. Player actions wait, so none can spend
        // money the tick is spending or change a row it has loaded. Entered before reading, as a running action may end the game.
        // The order-book lock is for readers of the book outside an action.
        using var actionsHeld = await TickGate.EnterTickAsync(ct);
        using var orderBook = await StockLimitOrderMatchingService.LockOrderBookAsync(ct);

        var gameState = await db.GameStates.FirstOrDefaultDeterministicAsync(ct);
        if (gameState is null)
        {
            logger.LogWarning("No game state found; skipping tick.");
            return 10;
        }

        if (gameState.GameEnded)
        {
            logger.LogInformation("Game has ended. Tick processing is frozen.");
            return Math.Max(1, gameState.TickIntervalSeconds);
        }

        gameState.CurrentTick++;
        gameState.LastTickAtUtc = DateTime.UtcNow;

        var ctxSw = Stopwatch.StartNew();
        var context = await BuildContextAsync(gameState, ct);
        ctxSw.Stop();

        var sw = Stopwatch.StartNew();
        var phaseSw = new Stopwatch();
        var phaseMs = new Dictionary<string, long>(orderedPhases.Count + 2)
        {
            [ContextLoadEntryName] = ctxSw.ElapsedMilliseconds,
        };

        foreach (var phase in orderedPhases)
        {
            phaseSw.Restart();
            try
            {
                await phase.ProcessAsync(context);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Tick {Tick} – phase {Phase} failed.", gameState.CurrentTick, phase.Name);
            }
            finally
            {
                phaseSw.Stop();
                phaseMs[phase.Name] = phaseSw.ElapsedMilliseconds;
            }
        }

        // Persist new inventory rows created during this tick (skip zero-quantity leftovers).
        var newToAdd = context.NewInventory.Where(i => i.Quantity > 0m).ToList();
        if (newToAdd.Count > 0)
        {
            db.Inventories.AddRange(newToAdd);
        }

        var newHistory = context.NewUnitResourceHistories
            .Where(entry => entry.InflowQuantity > 0m
                || entry.OutflowQuantity > 0m
                || entry.ConsumedQuantity > 0m
                || entry.ProducedQuantity > 0m)
            .ToList();
        if (newHistory.Count > 0)
        {
            db.BuildingUnitResourceHistories.AddRange(newHistory);
        }

        // Remove depleted tracked inventory (quantity ≤ 0) to keep the table lean.
        // NewInventory items are untracked so they can't be passed to RemoveRange.
        var depleted = context.InventoryByBuilding.Values
            .SelectMany(list => list)
            .Where(i => i.Quantity <= 0m && !context.NewInventory.Contains(i))
            .ToList();
        if (depleted.Count > 0)
        {
            db.Inventories.RemoveRange(depleted);
        }

        context.UnitChanges?.MarkChangedUnits(db);
        context.TrackStoppedBuildings(db);

        var saveSw = Stopwatch.StartNew();
        try
        {
            await BalanceMergingSave.SaveAsync(db, ct);
        }
        finally
        {
            saveSw.Stop();
            phaseMs[SaveEntryName] = saveSw.ElapsedMilliseconds;
        }

        var matchSw = Stopwatch.StartNew();
        await MatchStockOrdersAsync(gameState, ct);
        phaseMs["StockOrderMatching"] = matchSw.ElapsedMilliseconds;

        sw.Stop();
        var totalMs = ctxSw.ElapsedMilliseconds + sw.ElapsedMilliseconds;
        timingRecorder?.Record(gameState.CurrentTick, totalMs, phaseMs);
        await PersistTimingsAsync(gameState.CurrentTick, totalMs, phaseMs, ct);

        // Log per-phase breakdown when any phase exceeded the slow-phase threshold,
        // or when the total tick time is unexpectedly long.
        const long SlowPhaseThresholdMs = TickBudget.DefaultPhaseBudgetMs;
        var slowPhases = phaseMs.Where(kv => kv.Value >= SlowPhaseThresholdMs && !IsInfrastructureEntry(kv.Key)).OrderByDescending(kv => kv.Value).ToList();
        if (slowPhases.Count > 0 || sw.ElapsedMilliseconds > 500)
        {
            var breakdown = string.Join(", ", phaseMs.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}ms"));
            logger.LogWarning(
                "Tick {Tick} slow: ctx={CtxMs}ms allPhases={AllPhasesMs}ms total={TotalMs}ms — {Breakdown}",
                gameState.CurrentTick,
                ctxSw.ElapsedMilliseconds,
                sw.ElapsedMilliseconds,
                ctxSw.ElapsedMilliseconds + sw.ElapsedMilliseconds,
                breakdown);
        }
        else
        {
            logger.LogInformation(
                "Tick {Tick} completed in {ElapsedMs}ms  (ctx={CtxMs}ms, buildings={Buildings}, phases={Phases})",
                gameState.CurrentTick,
                ctxSw.ElapsedMilliseconds + sw.ElapsedMilliseconds,
                ctxSw.ElapsedMilliseconds,
                context.BuildingsById.Count,
                orderedPhases.Count);
        }

        return gameState.TickIntervalSeconds;
    }

    /// <summary>Stores the tick's timings after the tick has committed; a failure here only loses history, so it never fails the tick.</summary>
    private async Task PersistTimingsAsync(long tick, long totalMs, IReadOnlyDictionary<string, long> phaseMs, CancellationToken ct)
    {
        if (timingStore is null)
        {
            return;
        }

        try
        {
            await timingStore.SaveAsync(tick, totalMs, phaseMs, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Tick {Tick} – could not persist the tick timings.", tick);
        }
    }

    private async Task<TickContext> BuildContextAsync(GameState gameState, CancellationToken ct)
    {
        // Bulk-load all data needed by every phase.
        // EF Core change-tracking is required for entities we modify (BankAccount.Balance,
        // Inventory.Quantity, Brand, Building, ExchangeOrder, GameState).

        // AsSplitQuery prevents EF Core from generating a single SQL query with a Cartesian
        // product across three collection navigation properties (Units, PendingConfiguration.Units,
        // PendingConfiguration.Removals).  Without it, the same BuildingUnit row can appear
        // multiple times in the result set, and the subsequent ToDictionary call for
        // UnitsByBuildingPosition throws "An item with the same key has already been added."
        IQueryable<Building> buildingsQuery = db.Buildings;
        if (trackBuildingUnits)
        {
            buildingsQuery = buildingsQuery.Include(b => b.Units);
        }

        var allBuildings = await buildingsQuery
            .Include(b => b.PendingConfiguration)!.ThenInclude(p => p!.Units)
            .Include(b => b.PendingConfiguration)!.ThenInclude(p => p!.Removals)
            .AsSplitQuery()
            .ToListAsync(ct);
        // A demolished or foreclosed building takes no part in the tick. Banks stay: loans and deposits still refer to them.
        var buildings = allBuildings.Where(b => b.DestroyedAtUtc is null || b.Type == BuildingType.Bank).ToList();

        // Building units are the bulk of the rows (50,000 at 2,000 buildings). Tracked, they cost most of the context load and a pass of
        // change detection; untracked, only the units a phase actually changed are saved (see UntrackedUnitChanges, #646).
        UntrackedUnitChanges? unitChanges = null;
        Dictionary<Guid, List<BuildingUnit>> unitsOfBuilding;
        if (trackBuildingUnits)
        {
            unitsOfBuilding = buildings.ToDictionary(b => b.Id, b => b.Units.ToList());
        }
        else
        {
            var loadedUnits = await db.BuildingUnits.AsNoTracking().ToListAsync(ct);
            unitChanges = UntrackedUnitChanges.Capture(loadedUnits);
            var grouped = loadedUnits.GroupBy(u => u.BuildingId).ToDictionary(g => g.Key, g => g.ToList());
            unitsOfBuilding = buildings.ToDictionary(b => b.Id, b => grouped.GetValueOrDefault(b.Id) ?? []);
        }

        var companies = await db.Companies.ToListAsync(ct);
        var companySalarySettings = await db.CompanyCitySalarySettings
            .Include(setting => setting.City)
            .ToListAsync(ct);
        var cities = await db.Cities.ToListAsync(ct);
        var laborMarkets = await db.CityLaborMarkets.ToListAsync(ct);
        var lots = await db.BuildingLots
            .Where(lot => lot.OwnerCompanyId.HasValue)
            .ToListAsync(ct);
        var cityResources = await db.CityResources.ToListAsync(ct);
        var resourceTypes = await db.ResourceTypes.ToListAsync(ct);
        var productTypes = await db.ProductTypes.Include(p => p.Recipes).ToListAsync(ct);
        var brands = await db.Brands.ToListAsync(ct);
        var inventories = await db.Inventories.ToListAsync(ct);
        var mediaHouseUnits = await db.MediaHouseUnits.ToListAsync(ct);
        var exchangeOrders = await db.ExchangeOrders.Where(o => o.IsActive).ToListAsync(ct);
        var researchBudgets = await db.ProductResearchBudgets.ToListAsync(ct);

        // Pre-load current-tick weather snapshot for all cities (used by PowerDistributionPhase).
        var cityIdList = cities.Select(c => c.Id).ToList();
        var weatherByCity = await WeatherService.LoadCurrentSnapshotsAsync(db, cityIdList, gameState.CurrentTick, ct);

        // Build a city-keyed map of total absolute salary paid in the past
        // RecentSalaryWindowTicks ticks.  This implements the ROADMAP requirement
        // "the game currency collected by salaries in past 10 ticks".
        // Uses a single JOIN-free query: load only Id→CityId for buildings that
        // have LaborCost entries in the window, then group in memory.
        var salaryWindowStart = gameState.CurrentTick - GameConstants.RecentSalaryWindowTicks;
        var buildingCityLookup = allBuildings.ToDictionary(b => b.Id, b => b.CityId);
        var recentLaborEntries = await db.LedgerEntries
            .Where(e => e.Category == LedgerCategory.LaborCost
                && e.RecordedAtTick > salaryWindowStart
                && e.BuildingId.HasValue)
            .Select(e => new { e.BuildingId, e.Amount })
            .ToListAsync(ct);

        var recentSalaryByCity = new Dictionary<Guid, decimal>();
        foreach (var entry in recentLaborEntries)
        {
            if (!entry.BuildingId.HasValue) continue;
            if (!buildingCityLookup.TryGetValue(entry.BuildingId.Value, out var cityId)) continue;

            var amount = Math.Abs(entry.Amount);
            recentSalaryByCity[cityId] = recentSalaryByCity.GetValueOrDefault(cityId) + amount;
        }

        // Load persisted market-trend states so PublicSalesPhase can apply and evolve them.
        var trendStates = await db.MarketTrendStates.ToListAsync(ct);
        var trendStatesByKey = trendStates.ToDictionary(t => (t.CityId, t.ItemId));

        // Pre-load EUR FX rates for all city currencies used in this game.
        // These are used by purchasing and sales phases to normalise EUR-denominated
        // base prices into local city currency, preventing cross-city price distortions.
        var cityCurrencyCodes = cities.Select(c => c.CurrencyCode).Distinct().ToList();
        var eurFxRates = await FxRateHelper.BuildEurRatesLookupAsync(db, cityCurrencyCodes);

        // Build a position-keyed unit map and derive which units are currently under upgrade.
        // A unit is "under upgrade" when its building has a pending configuration plan containing
        // an IsChanged entry with TicksRequired > 0 whose AppliesAtTick is still in the future OR
        // equal to the current tick (because BuildingUpgradePhase runs at order 100, after all
        // operational phases — so a unit scheduled to apply this tick must still be offline for
        // purchasing, manufacturing, movement, mining, and sales in the same tick cycle).
        var unitsByBuildingPosition = buildings.ToDictionary(
            b => b.Id,
            b => unitsOfBuilding[b.Id].DistinctBy(u => (u.GridX, u.GridY)).ToDictionary(u => (u.GridX, u.GridY)));

        var unitsUnderUpgrade = new HashSet<Guid>();
        foreach (var building in buildings)
        {
            if (building.PendingConfiguration is null) continue;
            foreach (var planUnit in building.PendingConfiguration.Units)
            {
                if (!planUnit.IsChanged || planUnit.TicksRequired <= 0) continue;
                if (planUnit.AppliesAtTick < gameState.CurrentTick) continue;
                if (!unitsByBuildingPosition.TryGetValue(building.Id, out var posMap)) continue;
                if (posMap.TryGetValue((planUnit.GridX, planUnit.GridY), out var activeUnit))
                    unitsUnderUpgrade.Add(activeUnit.Id);
            }
        }

        // Load bank accounts (needed for OperatingCostPhase fund checks).
        var bankAccounts = await db.BankAccounts.ToListAsync(ct);

        // Load seasonal demand multipliers for all products (needed for PublicSalesPhase).
        var seasonalities = await db.DemandSeasonalities.ToListAsync(ct);
        var seasonalityByProductTypeId = seasonalities.ToDictionary(s => s.ProductTypeId);

        var currentCycle = await db.EconomicCycles
            .OrderByDescending(cycle => cycle.PhaseStartedTick)
            .FirstOrDefaultAsync(ct);
        var economicCycleIntensity = Math.Clamp(
            currentCycle?.IntensityFactor ?? 1.0m,
            GameConstants.EconomicCycleIntensityMin,
            GameConstants.EconomicCycleIntensityMax);

        var activeMarketEvents = await db.MarketEvents
            .Where(me => me.StartsAtTick <= gameState.CurrentTick && me.ExpiresAtTick >= gameState.CurrentTick)
            .ToListAsync(ct);

        // ── Load active global shock events ──────────────────────────────────────────────────────
        // Load ALL events still marked IsActive (including those that may have just expired),
        // so that GlobalEventPhase can update their IsActive/ResolvedAtUtc flags this tick.
        var activeGlobalEvents = await db.GlobalEvents
            .Where(ge => ge.IsActive)
            .ToListAsync(ct);

        // Events still within their active window for multiplier purposes.
        var nonExpiredEvents = activeGlobalEvents
            .Where(ge => ge.StartTick + ge.DurationTicks > gameState.CurrentTick)
            .ToList();

        var globalEventOperatingCostMultiplier = Math.Clamp(
            nonExpiredEvents.Aggregate(1m, (acc, next) => acc * next.OperatingCostMultiplier),
            GameConstants.MarketEventMultiplierMin,
            GameConstants.MarketEventMultiplierMax);

        var globalEventTradeRouteMultiplier = GlobalEventTradeRoutes.Multiplier(nonExpiredEvents, gameState.CurrentTick);

        var globalEventRdMultiplier = Math.Clamp(
            nonExpiredEvents.Aggregate(1m, (acc, next) => acc * next.RdMultiplier),
            GameConstants.MarketEventMultiplierMin,
            GameConstants.MarketEventMultiplierMax);

        // Mine efficiency is per-city: start with the global base (events without city restriction),
        // then multiply in any city-scoped events for each city that has one.
        var globalMineBase = nonExpiredEvents
            .Where(ge => !ge.AffectedCityId.HasValue)
            .Aggregate(1m, (acc, next) => acc * next.MineEfficiencyMultiplier);

        var globalEventMineEfficiencyByCityId = new Dictionary<Guid, decimal>();
        foreach (var city in cities)
        {
            var cityMineMultiplier = nonExpiredEvents
                .Where(ge => ge.AffectedCityId == city.Id)
                .Aggregate(globalMineBase, (acc, next) => acc * next.MineEfficiencyMultiplier);
            if (cityMineMultiplier != 1.0m) // only store deviations from neutral
                globalEventMineEfficiencyByCityId[city.Id] = Math.Clamp(
                    cityMineMultiplier, GameConstants.MarketEventMultiplierMin, GameConstants.MarketEventMultiplierMax);
        }
        // Ensure the global base is applied as default even if no per-city entry was added
        if (globalMineBase != 1.0m && globalEventMineEfficiencyByCityId.Count == 0)
        {
            foreach (var city in cities)
                globalEventMineEfficiencyByCityId[city.Id] = Math.Clamp(
                    globalMineBase, GameConstants.MarketEventMultiplierMin, GameConstants.MarketEventMultiplierMax);
        }

        var commodityShockByResource = activeMarketEvents
            .Where(me => me.EventType == MarketEventType.CommodityShock && me.AffectedResourceTypeId.HasValue)
            .GroupBy(me => me.AffectedResourceTypeId!.Value)
            .ToDictionary(
                group => group.Key,
                group => Math.Clamp(
                    group.Aggregate(1m, (acc, next) => acc * next.MagnitudeMultiplier),
                    GameConstants.MarketEventMultiplierMin,
                    GameConstants.MarketEventMultiplierMax));

        var interestRateMultiplierByCity = activeMarketEvents
            .Where(me => me.EventType == MarketEventType.InterestRateChange)
            .Where(me => me.AffectedCityId.HasValue)
            .GroupBy(me => me.AffectedCityId!.Value)
            .ToDictionary(
                group => group.Key,
                group => Math.Clamp(
                    group.Aggregate(1m, (acc, next) => acc * next.MagnitudeMultiplier),
                    GameConstants.MarketEventMultiplierMin,
                    GameConstants.MarketEventMultiplierMax));
        var globalInterestRateMultiplier = Math.Clamp(
            activeMarketEvents
                .Where(me => me.EventType == MarketEventType.InterestRateChange && !me.AffectedCityId.HasValue)
                .Aggregate(1m, (acc, next) => acc * next.MagnitudeMultiplier),
            GameConstants.MarketEventMultiplierMin,
            GameConstants.MarketEventMultiplierMax);

        var seasonalDemandMultiplierByCity = activeMarketEvents
            .Where(me => me.EventType == MarketEventType.SeasonalDemandSurge)
            .Where(me => me.AffectedCityId.HasValue)
            .GroupBy(me => me.AffectedCityId!.Value)
            .ToDictionary(
                group => group.Key,
                group => Math.Clamp(
                    group.Aggregate(1m, (acc, next) => acc * next.MagnitudeMultiplier),
                    GameConstants.MarketEventMultiplierMin,
                    GameConstants.MarketEventMultiplierMax));
        var globalSeasonalDemandMultiplier = Math.Clamp(
            activeMarketEvents
                .Where(me => me.EventType == MarketEventType.SeasonalDemandSurge && !me.AffectedCityId.HasValue)
                .Aggregate(1m, (acc, next) => acc * next.MagnitudeMultiplier),
            GameConstants.MarketEventMultiplierMin,
            GameConstants.MarketEventMultiplierMax);

        return new TickContext
        {
            Db = db,
            GameState = gameState,
            BuildingsById = buildings.ToDictionary(b => b.Id),
            CityByBuildingId = buildingCityLookup,
            BuildingsByType = buildings
                .GroupBy(b => b.Type)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase),
            UnitsByBuilding = unitsOfBuilding,
            UnitChanges = unitChanges,
            MediaHouseUnitsByBuilding = mediaHouseUnits
                .GroupBy(unit => unit.BuildingId)
                .ToDictionary(group => group.Key, group => group.ToList()),
            UnitsByBuildingPosition = unitsByBuildingPosition,
            InventoryByUnit = inventories
                .Where(i => i.BuildingUnitId.HasValue)
                .GroupBy(i => i.BuildingUnitId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList()),
            InventoryByBuilding = inventories
                .GroupBy(i => i.BuildingId)
                .ToDictionary(g => g.Key, g => g.ToList()),
            CompaniesById = companies.ToDictionary(c => c.Id),
            CitySalarySettingsByCompany = companySalarySettings
                .GroupBy(setting => setting.CompanyId)
                .ToDictionary(g => g.Key, g => g.ToList()),
            CitiesById = cities.ToDictionary(c => c.Id),
            LaborMarketsByCity = laborMarkets.ToDictionary(m => m.CityId),
            LotsByCompany = lots
                .GroupBy(lot => lot.OwnerCompanyId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList()),
            LotsByBuildingId = lots
                .Where(lot => lot.BuildingId.HasValue)
                .ToDictionary(lot => lot.BuildingId!.Value),
            ResourcesByCity = cityResources
                .GroupBy(cr => cr.CityId)
                .ToDictionary(g => g.Key, g => g.ToList()),
            ResourceTypesById = resourceTypes.ToDictionary(r => r.Id),
            ProductTypesById = productTypes.ToDictionary(p => p.Id),
            RecipesByProduct = productTypes.ToDictionary(p => p.Id, p => p.Recipes.ToList()),
            BrandsByCompany = brands
                .GroupBy(b => b.CompanyId)
                .ToDictionary(g => g.Key, g => g.ToList()),
            ActiveExchangeOrders = exchangeOrders,
            TickStartRemainingQuantityByInventoryId = inventories.ToDictionary(i => i.Id, i => i.Quantity),
            RecentSalaryByCity = recentSalaryByCity,
            TrendStatesByKey = trendStatesByKey,
            EurFxRates = eurFxRates,
            UnitsUnderUpgrade = unitsUnderUpgrade,
            ResearchBudgetsByKey = researchBudgets.ToDictionary(rb => (rb.CompanyId, rb.ProductTypeId)),
            WeatherByCity = weatherByCity,
            BankAccountsById = bankAccounts.ToDictionary(a => a.Id),
            SeasonalityByProductTypeId = seasonalityByProductTypeId,
            EconomicCycleIntensity = economicCycleIntensity,
            ActiveMarketEvents = activeMarketEvents,
            CommodityShockMultiplierByResourceId = commodityShockByResource,
            InterestRateMultiplierByCityId = interestRateMultiplierByCity,
            GlobalInterestRateMultiplier = globalInterestRateMultiplier,
            SeasonalDemandMultiplierByCityId = seasonalDemandMultiplierByCity,
            GlobalSeasonalDemandMultiplier = globalSeasonalDemandMultiplier,
            ActiveGlobalEvents = activeGlobalEvents,
            GlobalEventOperatingCostMultiplier = globalEventOperatingCostMultiplier,
            GlobalEventTradeRouteMultiplier = globalEventTradeRouteMultiplier,
            GlobalEventRdMultiplier = globalEventRdMultiplier,
            GlobalEventMineEfficiencyByCityId = globalEventMineEfficiencyByCityId,
        };
    }
}
