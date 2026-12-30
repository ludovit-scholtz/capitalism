using Api.Data.Entities;
using Api.Utilities;

namespace Api.Engine.Phases;

/// <summary>
/// Runs manufacturing units inside FACTORY buildings.
/// For each MANUFACTURING unit, consumes recipe inputs from incoming-linked units
/// and produces the configured product up to the unit's batch capacity.
/// </summary>
public sealed class ManufacturingPhase : ITickPhase
{
    public string Name => "Manufacturing";
    public int Order => 300;

    public async Task ProcessAsync(TickContext context)
    {
        if (!context.BuildingsByType.TryGetValue(BuildingType.Factory, out var factories))
            return;

        // One pass over the buildings instead of one scan per company (and per unit) below.
        var assetValues = context.ComputeAllCompanyAssetValues();
        var maxCompanyAssetValue = assetValues.Values.DefaultIfEmpty(0m).Max();

        foreach (var building in factories)
        {
            if (!context.UnitsByBuilding.TryGetValue(building.Id, out var units))
                continue;

            // Skip buildings with no power.
            var efficiency = context.GetOperationalEfficiency(building);
            if (efficiency <= 0m) continue;

            // Skip buildings suspended for insufficient funds (evaluated by OperatingCostPhase).
            if (building.IsSuspendedForFunds) continue;

            // Grid order, so that of two units sharing inputs the same one goes first, as the unit status assumes.
            foreach (var unit in units.OrderBy(u => u.GridY).ThenBy(u => u.GridX))
            {
                if (unit.UnitType != UnitType.Manufacturing) continue;
                if (context.UnitsUnderUpgrade.Contains(unit.Id)) continue;
                await ProcessManufacturingUnitAsync(context, building, unit, efficiency, assetValues, maxCompanyAssetValue);
            }
        }

    }

    private static async Task ProcessManufacturingUnitAsync(
        TickContext context,
        Building building,
        BuildingUnit unit,
        decimal efficiency,
        IReadOnlyDictionary<Guid, decimal> assetValues,
        decimal maxCompanyAssetValue)
    {
        if (!unit.ProductTypeId.HasValue) return;
        if (!context.ProductTypesById.TryGetValue(unit.ProductTypeId.Value, out var productType))
            return;
        if (!context.RecipesByProduct.TryGetValue(productType.Id, out var recipes) || recipes.Count == 0)
            return;

        // Power limits whole batches as before. Staffing scales on top of that with stochastic rounding (deterministic from
        // tick and unit), so a small shortfall cannot floor a one-batch unit to zero while the expected output stays proportional.
        var powerBatches = (int)Math.Floor(GameConstants.ManufacturingBatches(unit.Level) * TickContext.GetPowerEfficiency(building));
        var staffing = Math.Clamp(building.StaffingFactor, 0m, 1m);
        var maxBatches = staffing >= 1m
            ? powerBatches
            : (int)Math.Floor((powerBatches * staffing) + (decimal)Shared.Economy.LaborMarketCalculator.Roll(context.CurrentTick, unit.Id, salt: 3));

        // Collect available inputs from the manufacturing unit's own inventory
        // (filled by resource movement) AND from incoming-linked units.
        var inputInventories = new Dictionary<Guid, List<Inventory>>();

        // Own inventory first.
        if (context.InventoryByUnit.TryGetValue(unit.Id, out var ownInv))
        {
            foreach (var item in ownInv)
            {
                // Skip the output product – only consume recipe inputs.
                if (item.ProductTypeId == productType.Id && item.ResourceTypeId is null) continue;
                var key = item.ResourceTypeId ?? item.ProductTypeId ?? Guid.Empty;
                if (key == Guid.Empty) continue;
                if (!inputInventories.TryGetValue(key, out var list))
                {
                    list = [];
                    inputInventories[key] = list;
                }
                list.Add(item);
            }
        }

        // Then incoming-linked units.
        var incomingUnits = context.GetIncomingLinkedUnits(unit);
        foreach (var incoming in incomingUnits)
        {
            if (!context.InventoryByUnit.TryGetValue(incoming.Id, out var inv)) continue;
            foreach (var item in inv)
            {
                var key = item.ResourceTypeId ?? item.ProductTypeId ?? Guid.Empty;
                if (key == Guid.Empty) continue;
                if (!inputInventories.TryGetValue(key, out var list))
                {
                    list = [];
                    inputInventories[key] = list;
                }
                list.Add(item);
            }
        }

        // Determine how many batches can actually run based on available inputs.
        var inputBatches = int.MaxValue;
        foreach (var recipe in recipes)
        {
            var ingredientId = recipe.ResourceTypeId ?? recipe.InputProductTypeId;
            if (ingredientId is null) continue;

            var available = 0m;
            if (inputInventories.TryGetValue(ingredientId.Value, out var items))
                available = items.Sum(i => i.Quantity);

            var canMake = recipe.Quantity > 0m
                ? (int)Math.Floor(available / recipe.Quantity)
                : int.MaxValue;
            inputBatches = Math.Min(inputBatches, canMake);
        }

        var possibleBatches = Math.Min(maxBatches, inputBatches);

        if (possibleBatches <= 0)
        {
            if (inputBatches <= 0) NotifyInputHalt(context, building, unit, productType.Name); // else power or staff, not inputs
            return;
        }

        // Check output space.
        var outputQuantity = possibleBatches * productType.OutputQuantity;
        var space = context.GetUnitFreeSpace(unit);
        if (space <= 0m) return;

        if (outputQuantity > space)
        {
            // Reduce batches to fit available space.
            possibleBatches = productType.OutputQuantity > 0m
                ? (int)Math.Floor(space / productType.OutputQuantity)
                : 0;
            outputQuantity = possibleBatches * productType.OutputQuantity;
        }

        if (possibleBatches <= 0) return;

        // Consume inputs.
        decimal avgInputQuality = 0m;
        decimal totalInputSourcingCost = 0m;
        int qualitySamples = 0;
        foreach (var recipe in recipes)
        {
            var ingredientId = recipe.ResourceTypeId ?? recipe.InputProductTypeId;
            if (ingredientId is null) continue;

            var needed = possibleBatches * recipe.Quantity;
            if (!inputInventories.TryGetValue(ingredientId.Value, out var items)) continue;

            foreach (var item in items)
            {
                if (needed <= 0m) break;
                var consume = Math.Min(item.Quantity, needed);
                var withdrawn = context.WithdrawInventory(item, consume);
                if (withdrawn.Quantity <= 0m) continue;

                 if (item.BuildingUnitId.HasValue && item.BuildingUnitId.Value != unit.Id)
                 {
                    context.RecordUnitResourceHistory(
                        building.Id,
                        item.BuildingUnitId.Value,
                        item.ResourceTypeId,
                        item.ProductTypeId,
                        outflowQuantity: withdrawn.Quantity);
                    context.RecordUnitResourceHistory(
                        building.Id,
                        unit.Id,
                        item.ResourceTypeId,
                        item.ProductTypeId,
                        inflowQuantity: withdrawn.Quantity);
                 }

                context.RecordUnitResourceHistory(
                    building.Id,
                    unit.Id,
                    item.ResourceTypeId,
                    item.ProductTypeId,
                    consumedQuantity: withdrawn.Quantity);

                avgInputQuality += item.Quality * consume;
                totalInputSourcingCost += withdrawn.SourcingCostTotal;
                qualitySamples++;
                needed -= withdrawn.Quantity;
            }
        }

        // Calculate output quality: average of input quality, boosted by R&D brand quality.
        var baseQuality = qualitySamples > 0 && outputQuantity > 0m
            ? avgInputQuality / (possibleBatches * recipes.Sum(r => r.Quantity))
            : 0.5m;

        var brand = context.FindBrand(building.CompanyId, productType.Id, productType.Industry);
        var rdBonus = brand?.Quality ?? 0m;
        var quality = Math.Min(1m, baseQuality * 0.7m + rdBonus * 0.3m);

        var manufacturingOperatingCost = 0m;
        if (context.CompaniesById.TryGetValue(building.CompanyId, out var company)
            && context.CitiesById.TryGetValue(building.CityId, out var city))
        {
            var fundingAccount = context.GetBuildingFundingAccount(building);
            var salarySettings = context.CitySalarySettingsByCompany.GetValueOrDefault(company.Id, []);
            var salaryMultiplier = CompanyEconomyCalculator.GetSalaryMultiplier(salarySettings, city.Id);
            var hourlyWage = CompanyEconomyCalculator.GetEffectiveHourlyWage(city, salaryMultiplier, context.GetWageIndex(city.Id));
            var overheadRate = CompanyEconomyCalculator.ComputeAdministrationOverheadRate(
                company,
                context.AssetValueOrLive(assetValues, company.Id),
                maxCompanyAssetValue,
                context.CurrentTick);

            var laborCost = decimal.Round(
                possibleBatches * productType.BasicLaborHours * hourlyWage * (1m + overheadRate),
                2,
                MidpointRounding.AwayFromZero);
            var energyCost = decimal.Round(
                possibleBatches * productType.EnergyConsumptionMwh * GameConstants.EnergyPricePerMwh,
                2,
                MidpointRounding.AwayFromZero);
            manufacturingOperatingCost = laborCost + energyCost;
            await context.CoverChargeAsync(company.Id, manufacturingOperatingCost, city.CurrencyCode, fundingAccount, debitedRegardless: true);
            fundingAccount = context.GetBuildingFundingAccount(building);

            if (laborCost > 0m)
            {
                if (fundingAccount is not null)
                {
                    fundingAccount.Balance -= laborCost;
                }
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = company.Id,
                    BuildingId = building.Id,
                    BuildingUnitId = unit.Id,
                    BankAccountId = fundingAccount.IdFor(company.Id),
                    Category = LedgerCategory.LaborCost,
                    Description = $"Manufacturing labor for {productType.Name}",
                    Amount = -laborCost,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                    ProductTypeId = productType.Id,
                });
            }

            if (energyCost > 0m)
            {
                if (fundingAccount is not null)
                {
                    fundingAccount.Balance -= energyCost;
                }
                context.Db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CompanyId = company.Id,
                    BuildingId = building.Id,
                    BuildingUnitId = unit.Id,
                    BankAccountId = fundingAccount.IdFor(company.Id),
                    Category = LedgerCategory.EnergyCost,
                    Description = $"Manufacturing energy for {productType.Name}",
                    Amount = -energyCost,
                    RecordedAtTick = context.CurrentTick,
                    RecordedAtUtc = DateTime.UtcNow,
                    ProductTypeId = productType.Id,
                });
            }
        }

        // Produce output.
        var output = context.GetOrCreateUnitInventory(
            building.Id, unit.Id, null, productType.Id);
        context.AddInventory(output, outputQuantity, totalInputSourcingCost + manufacturingOperatingCost, quality);
        context.RecordUnitResourceHistory(
            building.Id,
            unit.Id,
            null,
            productType.Id,
            producedQuantity: outputQuantity);
    }

    private static void NotifyInputHalt(TickContext context, Building building, BuildingUnit unit, string productName)
    {
        if (!context.CompaniesById.TryGetValue(building.CompanyId, out var company))
        {
            return;
        }

        if (context.HasUnreadNotification(
            company.PlayerId,
            PlayerNotificationType.ProductionHalted,
            relatedEntityId: unit.Id,
            companyId: company.Id,
            buildingId: building.Id))
        {
            return;
        }

        PlayerNotificationService.Add(
            context.Db,
            company.PlayerId,
            PlayerNotificationType.ProductionHalted,
            new NotificationText(
                "productionHaltedInputs",
                "Production halted",
                $"{building.Name} cannot manufacture {productName} due to missing inputs.",
                new { building = building.Name, product = NotificationArgs.Item(context.ResourceTypesById, context.ProductTypesById, null, unit.ProductTypeId, productName) }),
            context.CurrentTick,
            company.Id,
            building.Id,
            buildingUnitId: unit.Id,
            severity: PlayerNotificationSeverity.Warning,
            relatedEntityType: "BUILDING_UNIT",
            relatedEntityId: unit.Id);
    }
}
