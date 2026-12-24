using Api.Data;
using Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests.Infrastructure;

/// <summary>
/// The money and logistics side of the benchmark world: media houses, banks with deposits and loans, trade routes, supply
/// contracts and government contracts. It draws nothing from the building generator's random sequence, and everything is
/// due within the first six ticks, so the warm-up and measured ticks all do this work.
/// </summary>
internal static partial class TickBenchmarkWorld
{
    /// <summary>The second factory building of each player: its units are purchase, manufacturing, storage and B2B sales.</summary>
    private const int FactoryBuilding = 4;

    /// <summary>The warm-up tick and the five ticks the PostgreSQL benchmark measures.</summary>
    private const int DueTicks = 6;

    private const int PurchaseUnit = 0;
    private const int StorageUnit = 2;
    private const int B2BUnit = 3;

    private static async Task SeedContractsAsync(
        AppDbContext db, TickBenchmarkScale scale, int seed, IReadOnlyList<City> cities, IReadOnlyList<ResourceType> resources, ProductType product)
    {
        Guid Company(int p) => DeterministicGuid(seed, "company", p);
        Guid BuildingId(int p) => DeterministicGuid(seed, "building", p * scale.BuildingsPerPlayer + FactoryBuilding);
        Guid Unit(int p, int u) => DeterministicGuid(seed, "unit", (p * scale.BuildingsPerPlayer + FactoryBuilding) * scale.UnitsPerBuilding + u);

        var sellerUnitIds = Enumerable.Range(0, scale.Players).Select(p => Unit(p, B2BUnit)).ToList();
        var sellerResources = await db.BuildingUnits.AsNoTracking()
            .Where(unit => sellerUnitIds.Contains(unit.Id))
            .ToDictionaryAsync(unit => unit.Id, unit => unit.ResourceTypeId!.Value);

        // One bank per city for the first players; every other player of such a city deposits there and borrows from it.
        var bankCount = Math.Min(cities.Count, scale.Players / 2);
        for (var bank = 0; bank < bankCount; bank++)
        {
            var bankId = DeterministicGuid(seed, "bankbldg", bank);
            db.Buildings.Add(ExtraBuilding(bankId, Company(bank), cities[bank], BuildingType.Bank, $"Bench bank {bank}", building =>
            {
                building.BaseCapitalDeposited = true;
                building.TotalDeposits = 10_000_000m;
                building.DepositInterestRatePercent = 5m;
                building.LendingInterestRatePercent = 10m;
            }));
            db.LoanOffers.Add(new LoanOffer
            {
                Id = DeterministicGuid(seed, "offer", bank), BankBuildingId = bankId, LenderCompanyId = Company(bank), AnnualInterestRatePercent = 10m,
                MaxPrincipalPerLoan = 100_000m, TotalCapacity = 100_000_000m, DurationTicks = 1_000, IsActive = true,
            });
        }

        for (var p = 0; p < scale.Players; p++)
        {
            var city = cities[p % cities.Count];
            var next = (p + 1) % scale.Players;

            var mediaId = DeterministicGuid(seed, "media", p);
            db.Buildings.Add(ExtraBuilding(mediaId, Company(p), city, BuildingType.MediaHouse, $"Bench media {p}", building =>
            {
                building.MediaType = MediaType.Newspaper;
                building.ContentBudgetPerTick = 10m;
            }));
            db.MediaHouseUnits.Add(new MediaHouseUnit
            {
                Id = DeterministicGuid(seed, "mediaun", p), BuildingId = mediaId, TargetCompanyId = Company(next), CampaignBudgetPerTick = 10m,
                BrandQualityBoostPerTick = 0.001m, LaborCostPerTick = 1m, EnergyCostPerTick = 1m, IsActive = true,
            });

            var bank = p % cities.Count;
            if (bank < bankCount && p != bank)
            {
                var bankId = DeterministicGuid(seed, "bankbldg", bank);
                db.BankAccounts.Add(new BankAccount
                {
                    Id = DeterministicGuid(seed, "deposit", p), CompanyId = Company(p), BankBuildingId = bankId, CurrencyCode = city.CurrencyCode,
                    Balance = 100_000m, DepositInterestRatePercent = 5m, DepositedAtTick = 0,
                    AccountNumber = (2_000_000_000_000_000L + p).ToString(), CreatedAtUtc = DateTime.UtcNow,
                });
                db.Loans.Add(new Loan
                {
                    Id = DeterministicGuid(seed, "loan", p), LoanOfferId = DeterministicGuid(seed, "offer", bank), BankBuildingId = bankId,
                    LenderCompanyId = Company(bank), BorrowerCompanyId = Company(p), OriginalPrincipal = 50_000m, RemainingPrincipal = 50_000m,
                    AnnualInterestRatePercent = 10m, DurationTicks = 1_000, TotalPayments = 1_000, NextPaymentTick = 1, DueTick = 1_000,
                });
            }

            // One delivery arrives on each of the first ticks.
            for (var tick = 1; tick <= DueTicks; tick++)
            {
                db.InterCityTradeRoutes.Add(new InterCityTradeRoute
                {
                    Id = DeterministicGuid(seed, "route", p * DueTicks + tick), CompanyId = Company(p), SourceBuildingId = BuildingId(p),
                    SourceBuildingUnitId = Unit(p, StorageUnit), DestinationBuildingId = BuildingId(next),
                    DestinationBuildingUnitId = Unit(next, PurchaseUnit), ResourceTypeId = resources[p % resources.Count].Id, Quantity = 1m,
                    PricePerUnit = 5m, ExpectedArrivalTick = tick, TransitTicks = 1, Status = TradeRouteStatus.InTransit,
                });
            }

            var resourceId = sellerResources[Unit(p, B2BUnit)];
            db.Inventories.Add(new Inventory
            {
                Id = DeterministicGuid(seed, "stock", p), BuildingId = BuildingId(p), BuildingUnitId = Unit(p, B2BUnit),
                ResourceTypeId = resourceId, Quantity = 100m, Quality = 0.5m,
            });
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = DeterministicGuid(seed, "supply", p), SellerCompanyId = Company(p), BuyerCompanyId = Company(next),
                SellerBuildingUnitId = Unit(p, B2BUnit), ResourceTypeId = resourceId, QuantityPerTick = 1m, PricePerUnit = 4m,
                DurationTicks = 1_000, RemainingTicks = 1_000, CurrencyCode = city.CurrencyCode, Status = SupplyContractStatus.Active,
            });

            // Every fourth player also has a government tender closing, with two bids to evaluate.
            if (p % 4 == 0)
            {
                var contractId = DeterministicGuid(seed, "tender", p);
                db.GovernmentContracts.Add(new GovernmentContract
                {
                    Id = contractId, CityId = city.Id, Title = $"Bench tender {p}", ProductTypeId = product.Id, QuantityRequired = 10m,
                    BudgetCap = 1_000m, DeadlineTick = 1 + p / 4 % DueTicks,
                });
                for (var bid = 0; bid < 2; bid++)
                {
                    db.ContractBids.Add(new ContractBid
                    {
                        Id = DeterministicGuid(seed, "bid", p * 2 + bid), ContractId = contractId, CompanyId = Company((p + bid) % scale.Players),
                        BidPricePerUnit = 10m + bid, EstimatedDeliveryTick = 50,
                    });
                }
            }
        }

        await FlushAsync(db);
    }

    /// <summary>Fails when one of the phases above had nothing to do: an idle phase would look fast in the benchmark.</summary>
    public static async Task AssertContractsDidWorkAsync(AppDbContext db)
    {
        var categories = await db.LedgerEntries.AsNoTracking().Select(entry => entry.Category).Distinct().ToListAsync();
        string[] expected =
        [
            LedgerCategory.MediaHouseExpense, LedgerCategory.MediaHouseContent, LedgerCategory.DepositInterestPaid,
            LedgerCategory.LoanInterestIncome, LedgerCategory.SupplyContractRevenue,
        ];
        Assert.Empty(expected.Except(categories));
        Assert.True(await db.InterCityTradeRoutes.AnyAsync(route => route.Status == TradeRouteStatus.Delivered), "No trade route was delivered.");
        Assert.True(
            await db.GovernmentContracts.AnyAsync(contract => contract.Title.StartsWith("Bench tender") && contract.Status != GovernmentContractStatus.Open),
            "No government tender was evaluated.");
    }

    private static Building ExtraBuilding(Guid id, Guid companyId, City city, string type, string name, Action<Building> configure)
    {
        var building = new Building
        {
            Id = id, CompanyId = companyId, CityId = city.Id, Type = type, Name = name, Latitude = city.Latitude, Longitude = city.Longitude,
            Level = 1, BuiltAtUtc = DateTime.UtcNow,
        };
        configure(building);
        return building;
    }
}
