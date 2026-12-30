using System.Reflection;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>Every row that moves money has a place in the statements, and each figure counts what its name says.</summary>
public sealed class LedgerStatementTotalsTests
{
    private static LedgerEntry Entry(string category, decimal amount, Guid companyId = default, Guid? buildingId = null, long tick = 1) => new()
    {
        Id = Guid.NewGuid(),
        CompanyId = companyId,
        BuildingId = buildingId,
        Category = category,
        Amount = amount,
        RecordedAtTick = tick,
        Description = "statement test",
        RecordedAtUtc = DateTime.UtcNow,
    };

    private static List<LedgerEntry> OtherRows() =>
    [
        Entry(LedgerCategory.SupplyContractRevenue, 1000m),
        Entry(LedgerCategory.EnergyRevenue, 200m),
        Entry(LedgerCategory.GridSurplusIncome, 30m),
        Entry(LedgerCategory.SupplyContractPenalty, 4m),
        Entry(LedgerCategory.SupplyContractPayment, -500m),
        Entry(LedgerCategory.SpotMarketEnergyCost, -60m),
        Entry(LedgerCategory.FuelCost, -70m),
        Entry(LedgerCategory.MediaHouseContent, -80m),
        Entry(LedgerCategory.GridFine, -9m),
        Entry(LedgerCategory.SupplyContractPenalty, -11m),
    ];

    [Fact]
    public void NetIncome_CountsContractsEnergyGridAndContent()
    {
        var rows = OtherRows();

        Assert.Equal(1234m, LedgerCalculator.GetTotalOtherIncome(rows));
        Assert.Equal(500m, LedgerCalculator.GetTotalPurchasingCosts(rows));
        Assert.Equal(130m, LedgerCalculator.GetTotalEnergyCosts(rows));
        Assert.Equal(80m, LedgerCalculator.GetTotalMarketingCosts(rows));
        Assert.Equal(20m, LedgerCalculator.GetTotalOtherCosts(rows));
        Assert.Equal(1234m - 730m, LedgerCalculator.ComputeNetIncome(rows));
    }

    [Fact]
    public void Spoilage_IsNotCountedASecondTime()
    {
        // The goods were expensed when they were bought, and no money leaves when they spoil.
        LedgerEntry[] rows = [Entry(LedgerCategory.SpoilageLoss, -100m), Entry(LedgerCategory.DiscardedResources, -50m)];

        Assert.Equal(0m, LedgerCalculator.ComputeNetIncome(rows));
    }

    [Fact]
    public void TaxableIncome_IsNotChangedByTheRowsAddedToTheStatement()
    {
        var rows = OtherRows();
        rows.Add(Entry(LedgerCategory.Revenue, 100m));

        Assert.Equal(100m, LedgerCalculator.ComputeTaxableIncome(rows));
    }

    [Fact]
    public void CashFromOperations_CountsTaxAndOtherCosts()
    {
        LedgerEntry[] rows =
        [
            Entry(LedgerCategory.Revenue, 1000m),
            Entry(LedgerCategory.Tax, -150m),
            Entry(LedgerCategory.MergerTax, -40m),
            Entry(LedgerCategory.Other, -10m),
            Entry(LedgerCategory.DepositInterestReceived, 25m),
        ];

        Assert.Equal(1000m - 150m - 40m - 10m, LedgerCalculator.ComputeCashFromOperations(rows, 25m));
    }

    [Fact]
    public void ConstructionCashFlow_CountsBuildingAndUpgrades()
    {
        LedgerEntry[] rows = [Entry(LedgerCategory.ConstructionCost, -300m), Entry(LedgerCategory.UnitUpgrade, -20m)];

        Assert.Equal(-320m, LedgerCalculator.GetConstructionCashFlow(rows));
    }

    [Fact]
    public void EveryCategory_HasAPlaceInTheStatements()
    {
        string[] linesOfTheirOwn =
        [
            LedgerCategory.ShippingCost, LedgerCategory.LaborCost, LedgerCategory.Tax, LedgerCategory.PropertyMaintenance,
            LedgerCategory.MediaHouseIncome, LedgerCategory.RentIncome, LedgerCategory.DepositInterestReceived,
            LedgerCategory.DepositInterestPaid, LedgerCategory.LoanInterestIncome, LedgerCategory.LoanInterestExpense,
            LedgerCategory.LoanPenalty,
        ];
        // No money moves: goods already paid for are written off, or a value is only noted.
        string[] noCash = [LedgerCategory.SpoilageLoss, LedgerCategory.DiscardedResources, LedgerCategory.BrandQualityRecord];
        var placed = linesOfTheirOwn
            .Concat(LedgerCalculator.RevenueCategories)
            .Concat(LedgerCalculator.PurchasingCategories)
            .Concat(LedgerCalculator.EnergyCategories)
            .Concat(LedgerCalculator.MarketingCategories)
            .Concat(LedgerCalculator.OtherIncomeCategories)
            .Concat(LedgerCalculator.OtherCostCategories)
            .Concat(LedgerCalculator.NotOperatingProfit)
            .Concat(noCash)
            .ToHashSet();

        var all = typeof(LedgerCategory)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);

        Assert.Empty(all.Where(category => !placed.Contains(category)));
    }

    [Fact]
    public async Task InstallingUnits_WritesARowOnThePayingAccount()
    {
        await using var factory = new ApiWebApplicationFactory();
        _ = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");
        var player = new Player { Id = Guid.NewGuid(), Email = $"units-{Guid.NewGuid():N}@test.com", DisplayName = "Units", PasswordHash = "x" };
        var company = new Company { Id = Guid.NewGuid(), PlayerId = player.Id, Name = "Unit Builder" };
        var account = new BankAccount { Id = Guid.NewGuid(), CompanyId = company.Id, CurrencyCode = city.CurrencyCode, Balance = 1_000_000m, AccountNumber = Guid.NewGuid().ToString("N")[..16], CreatedAtUtc = DateTime.UtcNow };
        var building = new Building
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, CityId = city.Id, Type = BuildingType.Factory, Name = "Works",
            BankAccountId = account.Id, Latitude = city.Latitude, Longitude = city.Longitude, BuiltAtUtc = DateTime.UtcNow,
        };
        var plan = new BuildingConfigurationPlan { Id = Guid.NewGuid(), BuildingId = building.Id, AppliesAtTick = 5, TotalTicksRequired = 1 };
        plan.Units.Add(new BuildingConfigurationPlanUnit
        {
            Id = Guid.NewGuid(), BuildingConfigurationPlanId = plan.Id, UnitType = UnitType.Manufacturing, Level = 1,
            IsChanged = true, AppliesAtTick = 5, TicksRequired = 1,
        });
        db.AddRange(player, company, account, building, plan);
        await db.SaveChangesAsync();

        await BuildingConfigurationService.ApplyDuePlansAsync(db, 5);
        await db.SaveChangesAsync();

        var row = await db.LedgerEntries.SingleAsync(e => e.CompanyId == company.Id);
        Assert.Equal(LedgerCategory.ConstructionCost, row.Category);
        Assert.Equal(account.Id, row.BankAccountId);
        Assert.Equal(account.Balance - 1_000_000m, row.Amount);
        Assert.True(row.Amount < 0m);
    }

    [Fact]
    public async Task CompanyLedger_ListsOtherLinesAndLeavesTheSalePriceOutOfRevenue()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var register = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation Register($input: RegisterInput!) { register(input: $input) { token } }",
            new { input = new { email = $"statement-{Guid.NewGuid():N}@test.com", displayName = "Statement", password = "Password1!" } });
        var token = register.GetProperty("data").GetProperty("register").GetProperty("token").GetString()!;
        var me = await TestHelpers.ExecuteGraphQlAsync(client, "{ me { id } }", token: token);
        var playerId = Guid.Parse(me.GetProperty("data").GetProperty("me").GetProperty("id").GetString()!);

        var companyId = Guid.NewGuid();
        var buildingId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");
            var tick = (await db.GameStates.SingleAsync()).CurrentTick;
            db.Companies.Add(new Company { Id = companyId, PlayerId = playerId, Name = "Statements" });
            db.Buildings.Add(new Building
            {
                Id = buildingId, CompanyId = companyId, CityId = city.Id, Type = BuildingType.Factory, Name = "Sold Factory",
                Latitude = city.Latitude, Longitude = city.Longitude, BuiltAtUtc = DateTime.UtcNow,
            });
            var rows = OtherRows();
            foreach (var row in rows)
            {
                row.CompanyId = companyId;
                row.RecordedAtTick = tick;
            }

            rows.Add(Entry(LedgerCategory.Revenue, 50m, companyId, buildingId, tick));
            rows.Add(Entry(LedgerCategory.BuildingSale, 9000m, companyId, buildingId, tick));
            rows.Add(Entry(LedgerCategory.BuildingAcquisition, -8000m, companyId, buildingId, tick));
            rows.Add(Entry(LedgerCategory.UnitUpgrade, -700m, companyId, buildingId, tick));
            db.LedgerEntries.AddRange(rows);
            await db.SaveChangesAsync();
        }

        var data = (await TestHelpers.ExecuteGraphQlAsync(
            client,
            """
            query Statements($companyId: UUID!) {
              companyLedger(companyId: $companyId) {
                totalOtherIncome totalOtherCosts netIncome buildingSummaries { revenue costs }
              }
              companyCityFinancialBreakdown(companyId: $companyId) { revenue }
              otherIncome: ledgerDrillDown(companyId: $companyId, category: "OTHER_INCOME") { amount }
              otherCosts: ledgerDrillDown(companyId: $companyId, category: "OTHER") { amount }
              purchasing: ledgerDrillDown(companyId: $companyId, category: "PURCHASING_COST") { amount }
            }
            """,
            new { companyId },
            token)).GetProperty("data");

        var ledger = data.GetProperty("companyLedger");
        Assert.Equal(1234m, ledger.GetProperty("totalOtherIncome").GetDecimal());
        Assert.Equal(20m, ledger.GetProperty("totalOtherCosts").GetDecimal());
        Assert.Equal(1284m - 730m, ledger.GetProperty("netIncome").GetDecimal());
        Assert.Equal(50m, ledger.GetProperty("buildingSummaries")[0].GetProperty("revenue").GetDecimal());
        Assert.Equal(0m, ledger.GetProperty("buildingSummaries")[0].GetProperty("costs").GetDecimal());
        Assert.Equal(50m, data.GetProperty("companyCityFinancialBreakdown")[0].GetProperty("revenue").GetDecimal());

        decimal Sum(string name) => data.GetProperty(name).EnumerateArray().Sum(e => e.GetProperty("amount").GetDecimal());
        Assert.Equal(1234m, Sum("otherIncome"));
        Assert.Equal(-20m, Sum("otherCosts"));
        Assert.Equal(-500m, Sum("purchasing"));
    }
}
