using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Engine.Phases;

/// <summary>
/// Collects rent revenue from APARTMENT and COMMERCIAL buildings, applies constant
/// operating costs, and adjusts occupancy toward equilibrium.
///
/// ROADMAP rules implemented:
/// • Occupancy never drops below 50% due to overpricing (50% floor).
/// • Max achievable occupancy is 90% when priced at the location-adjusted market rate
///   + 10%; drops further to 50% above that threshold.
/// • Max achievable occupancy is 100% when priced below 60% of the adjusted rate.
/// • Constant operating costs equal rent income at 75% occupancy, so the property
///   breaks even at 75% occupancy and is profitable above it.
/// • The market rate is adjusted for the lot's PopulationIndex (location advantage).
/// </summary>
public sealed class RentPhase : ITickPhase
{
    public string Name => "Rent";
    public int Order => 900;

    /// <summary>Rows of the income history kept per building (the sparkline reads the last 100 ticks).</summary>
    public const int HistoryRetentionTicks = 100;

    /// <summary>History older than <see cref="HistoryRetentionTicks"/> is deleted once per in-game day.</summary>
    public const int HistoryPruneIntervalTicks = 24;

    public async Task ProcessAsync(TickContext context)
    {
        var rented = PrepareBuildings(context, BuildingType.Apartment)
            .Concat(PrepareBuildings(context, BuildingType.Commercial))
            .ToList();
        await CollectByAccountAsync(context, rented);

        await PruneOldHistoryAsync(context);
    }

    /// <summary>
    /// One delete for all buildings instead of a <c>DbSet.Local</c> lookup per building: every <c>Local</c> access runs a full
    /// change-detection pass over all tracked entities, and <c>Local</c> only ever held the rows added in this very tick, so the old
    /// per-building prune never deleted anything (#646).
    /// </summary>
    private static async Task PruneOldHistoryAsync(TickContext context)
    {
        if (context.CurrentTick % HistoryPruneIntervalTicks != 0)
        {
            return;
        }

        var threshold = context.CurrentTick - HistoryRetentionTicks;
        if (context.Db.Database.IsRelational())
        {
            await context.Db.RentalIncomeRecords.Where(record => record.Tick < threshold).ExecuteDeleteAsync();
        }
        else
        {
            context.Db.RentalIncomeRecords.RemoveRange(await context.Db.RentalIncomeRecords.Where(record => record.Tick < threshold).ToListAsync());
        }
    }

    /// <summary>A rented building with what it costs and earns this tick.</summary>
    private sealed record Rented(Building Building, Company Company, City City, decimal Costs, decimal Income);

    private static IEnumerable<Rented> PrepareBuildings(TickContext context, string buildingType)
    {
        if (!context.BuildingsByType.TryGetValue(buildingType, out var buildings))
            yield break;

        foreach (var building in buildings)
        {
            // Activate pending rent change if the activation tick has been reached.
            if (building.PendingPricePerSqm.HasValue
                && building.PendingPriceActivationTick.HasValue
                && context.CurrentTick >= building.PendingPriceActivationTick.Value)
            {
                building.PricePerSqm = building.PendingPricePerSqm.Value;
                building.PendingPricePerSqm = null;
                building.PendingPriceActivationTick = null;
            }

            if (!building.OccupancyPercent.HasValue)
            {
                building.OccupancyPercent = GameConstants.PropertyInitialOccupancyPercent;
            }

            if (!building.TotalAreaSqm.HasValue || building.TotalAreaSqm.Value <= 0m)
            {
                building.TotalAreaSqm = GameConstants.DefaultPropertyAreaSqm(building.Type) ?? 0m;
            }

            if (building.PricePerSqm is null || building.TotalAreaSqm is null || building.TotalAreaSqm.Value <= 0m || building.OccupancyPercent is null)
                continue;
            if (!context.CompaniesById.TryGetValue(building.CompanyId, out var company))
                continue;
            if (!context.CitiesById.TryGetValue(building.CityId, out var city))
                continue;

            if (city.AverageRentPerSqm <= 0m) continue;

            // ── Constant operating costs ────────────────────────────────────────────
            // Costs are set equal to rent revenue at 75% occupancy, so the building
            // breaks even at 75% and is profitable above it.
            var constantCosts = building.PricePerSqm.Value
                                * building.TotalAreaSqm.Value
                                * GameConstants.PropertyBreakevenOccupancy;
            var rentIncome = building.PricePerSqm.Value
                             * building.TotalAreaSqm.Value
                             * building.OccupancyPercent.Value / 100m;

            yield return new Rented(building, company, city, constantCosts, rentIncome);
        }
    }

    /// <summary>
    /// This tick's rent arrives in the accounts that pay the maintenance, so a deposit is drawn on only when the company's
    /// ordinary accounts and these buildings' rent cannot meet it, and then only for the accounts that would end short.
    /// </summary>
    private static async Task CollectByAccountAsync(TickContext context, List<Rented> rented)
    {
        // By the currency of the paying account: DepositorAccountPhase makes sure one exists in the city's, so it differs
        // only for a building assigned to an account of another currency.
        var funded = rented.Select(property => (Property: property, Account: context.GetBuildingFundingAccount(property.Building))).ToList();
        foreach (var inCurrency in funded
            .GroupBy(item => (item.Property.Company.Id, Currency: item.Account?.CurrencyCode ?? item.Property.City.CurrencyCode)).ToList())
        {
            var (companyId, currencyCode) = inCurrency.Key;
            var accounts = inCurrency.GroupBy(item => item.Account, item => item.Property).ToList();
            // A building assigned to its bank's own capital is paid from that capital, which neither side counts.
            var missing = accounts
                    .Where(onAccount => onAccount.Key is not { IsBaseCapitalDeposit: true })
                    .Sum(onAccount => onAccount.Sum(property => property.Costs - property.Income))
                - CompanyBankingService.GetOrdinaryBalance(context.GetCompanyBankAccounts(companyId).ToList(), currencyCode);

            foreach (var onAccount in accounts)
            {
                var account = onAccount.Key;
                if (missing > 0m && account is not { IsBaseCapitalDeposit: true })
                {
                    var shortfall = Math.Min(
                        missing, onAccount.Sum(property => property.Costs - property.Income) - Math.Max(0m, account?.Balance ?? 0m));
                    if (shortfall > 0m)
                    {
                        await context.CoverFromDepositsAsync(companyId, shortfall, currencyCode, account, convertOwnCurrencies: true);
                        missing -= shortfall;
                    }
                }

                account ??= context.GetBuildingFundingAccount(onAccount.First().Building);
                foreach (var property in onAccount)
                {
                    CollectRent(context, property, account);
                }
            }
        }
    }

    private static void CollectRent(TickContext context, Rented property, BankAccount? fundingAccount)
    {
        var (building, company, city, constantCosts, rentIncome) = property;
        // Apply the lot's PopulationIndex to derive the location-adjusted market rate.
        // Buildings in prime locations (high index) have a higher reference rate.
        var populationIndex = context.LotsByBuildingId.TryGetValue(building.Id, out var lot)
            && lot.PopulationIndex > 0m ? lot.PopulationIndex : 1m;
        var adjustedMarketRate = city.AverageRentPerSqm * populationIndex;

        if (constantCosts > 0m && fundingAccount is not null)
        {
            fundingAccount.Balance -= constantCosts;
            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                BuildingId = building.Id,
                BankAccountId = fundingAccount.Id,
                Category = LedgerCategory.PropertyMaintenance,
                Description = $"Property maintenance – {building.Name}",
                Amount = -constantCosts,
                RecordedAtTick = context.CurrentTick,
                RecordedAtUtc = DateTime.UtcNow
            });
        }

        // ── Rent income ─────────────────────────────────────────────────────────
        if (rentIncome > 0m)
        {
            if (fundingAccount is not null)
            {
                fundingAccount.Balance += rentIncome;
            }

            context.Db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                BuildingId = building.Id,
                BankAccountId = fundingAccount?.Id,
                Category = LedgerCategory.RentIncome,
                Description = $"Rent income – {building.Name}",
                Amount = rentIncome,
                RecordedAtTick = context.CurrentTick,
                RecordedAtUtc = DateTime.UtcNow
            });
        }

        // ── Write RentalIncomeRecord for sparkline history ──────────────────────
        var currencyCode = city.CurrencyCode ?? "EUR";
        context.Db.RentalIncomeRecords.Add(new RentalIncomeRecord
        {
            Id = Guid.NewGuid(),
            BuildingId = building.Id,
            Tick = context.CurrentTick,
            Revenue = rentIncome,
            Costs = constantCosts,
            OccupancyPercent = building.OccupancyPercent.Value,
            RentPerSqm = building.PricePerSqm!.Value,
            CurrencyCode = currencyCode
        });

        // ── Occupancy adjustment ────────────────────────────────────────────────
        var priceRatio = building.PricePerSqm.Value / adjustedMarketRate;

        // Determine the maximum achievable occupancy based on pricing position.
        decimal maxOccupancy = ComputeMaxOccupancy(priceRatio);

        // Drift toward maxOccupancy at a rate proportional to the price deviation.
        var gap = maxOccupancy - building.OccupancyPercent.Value;
        if (Math.Abs(gap) > 0.001m)
        {
            // The adjustment speed is slower when going up (filling vacancies is slower
            // than losing tenants due to overpricing).
            var adjustmentMultiplier = gap > 0m ? 0.5m : 1.0m;
            var delta = Math.Abs(priceRatio - 1m) * GameConstants.OccupancyAdjustmentRate * adjustmentMultiplier;
            delta = Math.Max(delta, GameConstants.OccupancyAdjustmentRate * 0.1m); // minimum drift rate

            if (gap > 0m)
                building.OccupancyPercent = Math.Min(maxOccupancy, building.OccupancyPercent.Value + delta);
            else
                building.OccupancyPercent = Math.Max(maxOccupancy, building.OccupancyPercent.Value - delta);
        }
    }

    /// <summary>
    /// Returns the maximum achievable occupancy for a building based on the ratio of
    /// the player's asking rent to the location-adjusted market rate.
    /// </summary>
    internal static decimal ComputeMaxOccupancy(decimal priceRatio)
    {
        if (priceRatio > GameConstants.OccupancyNinetyPctCapPriceRatio)
        {
            // Overpriced: occupancy floors at 50%
            return GameConstants.OccupancyOverpricedFloor;
        }

        if (priceRatio <= GameConstants.OccupancyFullCapPriceRatio)
        {
            // Below 60% of market: full occupancy possible
            return 100m;
        }

        // Between 60% and 110% of market: linear interpolation from 100% down to 90%.
        // At priceRatio=0.60 → 100%; at priceRatio=1.10 → 90%
        var range = GameConstants.OccupancyNinetyPctCapPriceRatio - GameConstants.OccupancyFullCapPriceRatio; // 0.50
        var factor = (priceRatio - GameConstants.OccupancyFullCapPriceRatio) / range;
        return 100m - factor * (100m - GameConstants.OccupancyNinetyPctCap); // 100 - factor * 10
    }
}
