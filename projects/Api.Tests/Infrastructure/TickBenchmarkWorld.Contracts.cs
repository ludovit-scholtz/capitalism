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
    /// <summary>The warm-up tick and the five ticks the PostgreSQL benchmark measures.</summary>
    internal const int DueTicks = 6;

    private const int DepotStorage = 0;
    private const int DepotPurchase = 1;
    private const int DepotB2B = 2;

    private static async Task SeedContractsAsync(
        AppDbContext db, TickBenchmarkScale scale, int seed, IReadOnlyList<City> cities, ProductType product)
    {
        Guid Company(int p) => DeterministicGuid(seed, "company", p);
        // Numbered after the generated buildings, so "the first factory by id" stays a production factory.
        Guid Depot(int p) => DeterministicGuid(seed, "depot", scale.Buildings + p);
        Guid DepotUnit(int p, int u) => DeterministicGuid(seed, "depotun", p * 3 + u);

        // Contract and trade goods are a product no factory or shop handles, so the receiving units never fill up.
        var goods = await db.ProductTypes.AsNoTracking().OrderBy(p => p.Name).Skip(1).FirstAsync();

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

            // The purchase unit (which never buys) receives the trade routes and the supply contract, and B2B sales supplies one.
            db.Buildings.Add(ExtraBuilding(Depot(p), Company(p), city, BuildingType.Factory, $"Bench depot {p}", _ => { }));
            string[] depotUnits = [UnitType.Storage, UnitType.Purchase, UnitType.B2BSales];
            for (var u = 0; u < depotUnits.Length; u++)
            {
                db.BuildingUnits.Add(new BuildingUnit
                {
                    Id = DepotUnit(p, u), BuildingId = Depot(p), UnitType = depotUnits[u], GridX = u, GridY = 0, Level = 1,
                    ProductTypeId = goods.Id,
                    // Orders the previous player's routes, at a price below anything it could buy locally.
                    MaxPrice = u == DepotPurchase ? 5m : 0m,
                    VendorLockCompanyId = u == DepotPurchase ? Company((p + scale.Players - 1) % scale.Players) : null,
                });
            }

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
                    Id = DeterministicGuid(seed, "route", p * DueTicks + tick), CompanyId = Company(p), SourceBuildingId = Depot(p),
                    SourceBuildingUnitId = DepotUnit(p, DepotStorage), DestinationBuildingId = Depot(next),
                    DestinationBuildingUnitId = DepotUnit(next, DepotPurchase), ProductTypeId = goods.Id, Quantity = 1m,
                    PricePerUnit = 5m, ExpectedArrivalTick = tick, TransitTicks = 1, Status = TradeRouteStatus.InTransit,
                });
            }

            db.Inventories.Add(new Inventory
            {
                Id = DeterministicGuid(seed, "stock", p), BuildingId = Depot(p), BuildingUnitId = DepotUnit(p, DepotB2B),
                ProductTypeId = goods.Id, Quantity = 50m, Quality = 0.5m,
            });
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = DeterministicGuid(seed, "supply", p), SellerCompanyId = Company(p), BuyerCompanyId = Company(next),
                SellerBuildingUnitId = DepotUnit(p, DepotB2B), ProductTypeId = goods.Id, QuantityPerTick = 1m, PricePerUnit = 4m,
                DurationTicks = 1_000, RemainingTicks = 1_000, CurrencyCode = city.CurrencyCode, Status = SupplyContractStatus.Active,
            });

            // Every third player also has a government tender closing, with two bids to evaluate.
            if (p % 3 == 0)
            {
                var contractId = DeterministicGuid(seed, "tender", p);
                db.GovernmentContracts.Add(new GovernmentContract
                {
                    Id = contractId, CityId = city.Id, Title = $"Bench tender {p}", ProductTypeId = product.Id, QuantityRequired = 10m,
                    BudgetCap = 1_000m, DeadlineTick = 1 + p / 3 % DueTicks,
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

    /// <summary>
    /// Fails when a ledger-writing phase above was idle on a tick after the warm-up, or due routes and tenders were left
    /// over: an idle phase would look fast.
    /// </summary>
    public static async Task AssertContractsDidWorkAsync(AppDbContext db)
    {
        var lastTick = await db.GameStates.AsNoTracking().OrderBy(state => state.Id).Select(state => state.CurrentTick).FirstOrDefaultAsync();
        var rows = await db.LedgerEntries.AsNoTracking().Select(entry => new { entry.RecordedAtTick, entry.Category }).Distinct().ToListAsync();
        string[] expected =
        [
            LedgerCategory.MediaHouseExpense, LedgerCategory.MediaHouseContent, LedgerCategory.DepositInterestPaid,
            LedgerCategory.LoanInterestIncome, LedgerCategory.SupplyContractRevenue,
        ];
        for (var tick = 2L; tick <= lastTick; tick++)
        {
            var missing = expected.Except(rows.Where(row => row.RecordedAtTick == tick).Select(row => row.Category));
            Assert.True(!missing.Any(), $"Tick {tick} had no {string.Join(", ", missing)}.");
        }

        Assert.False(
            await db.InterCityTradeRoutes.AnyAsync(route => route.ExpectedArrivalTick <= lastTick && route.Status != TradeRouteStatus.Delivered),
            "A due trade route was not delivered.");
        Assert.False(
            await db.GovernmentContracts.AnyAsync(contract => contract.Title.StartsWith("Bench tender")
                && contract.DeadlineTick <= lastTick && contract.Status == GovernmentContractStatus.Open),
            "A due government tender was not evaluated.");
        Assert.False(await db.Buildings.AnyAsync(building => building.IsSuspendedForFunds), "Part of the world ran out of money.");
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
