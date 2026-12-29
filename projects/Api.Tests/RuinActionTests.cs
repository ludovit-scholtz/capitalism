using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Engine.Phases;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Api.Tests;

/// <summary>What can no longer be done with a demolished building.</summary>
public sealed class RuinActionTests
{
    private const long DefaultedAtTick = 100L;

    private sealed record World(AppDbContext Db, Company Owner, Building Building, BankAccount Account, Company Buyer);

    private static TickProcessor CreateProcessor(IServiceScope scope)
        => new(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetServices<ITickPhase>(),
            NullLogger<TickProcessor>.Instance);

    private static async Task<World> SeedAsync(IServiceScope scope, Guid? ownerPlayerId = null)
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");
        Company AddCompany(string name, Guid? playerId = null)
        {
            var player = new Player
            {
                Id = Guid.NewGuid(), Email = $"ruin-{Guid.NewGuid():N}@test.com", DisplayName = name,
                PasswordHash = "hash", Role = PlayerRole.Player,
            };
            if (playerId is null)
            {
                db.Players.Add(player);
            }

            var company = new Company { Id = Guid.NewGuid(), PlayerId = playerId ?? player.Id, Name = name };
            db.Companies.Add(company);
            return company;
        }

        var owner = AddCompany("Ruin Owner", ownerPlayerId);
        var buyer = AddCompany("Ruin Buyer");
        var building = new Building
        {
            Id = Guid.NewGuid(), CompanyId = owner.Id, CityId = city.Id, Type = BuildingType.Factory,
            Name = "Foreclosure Factory", Level = 1,
        };
        db.Buildings.Add(building);
        var account = new BankAccount
        {
            Id = Guid.NewGuid(), AccountNumber = "9000000000000001", CurrencyCode = city.CurrencyCode, CompanyId = owner.Id,
        };
        db.BankAccounts.Add(account);
        await db.SaveChangesAsync();
        return new World(db, owner, building, account, buyer);
    }

    private static decimal Money(AppDbContext db, Guid companyId)
        => db.BankAccounts.AsNoTracking().Where(a => a.CompanyId == companyId).Sum(a => a.Balance);

    private static BuildingSaleOffer AddOffer(AppDbContext db, Guid buildingId, Company buyer, decimal amount, string currency)
    {
        var offer = new BuildingSaleOffer
        {
            Id = Guid.NewGuid(),
            OfferVersion = Guid.NewGuid(),
            BuildingId = buildingId,
            BuyerPlayerId = buyer.PlayerId,
            BuyerCompanyId = buyer.Id,
            OfferedPrice = amount,
            EscrowAmount = amount,
            EscrowCurrencyCode = currency,
            Status = BuildingSaleOfferStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.BuildingSaleOffers.Add(offer);
        return offer;
    }

    private static BuildingConfigurationPlan AddPlan(AppDbContext db, Guid buildingId, long appliesAtTick)
    {
        var plan = new BuildingConfigurationPlan
        {
            Id = Guid.NewGuid(),
            BuildingId = buildingId,
            AppliesAtTick = appliesAtTick,
            TotalTicksRequired = 1,
        };
        plan.Units.Add(new BuildingConfigurationPlanUnit
        {
            Id = Guid.NewGuid(),
            BuildingConfigurationPlanId = plan.Id,
            UnitType = UnitType.Storage,
            Level = 1,
            AppliesAtTick = appliesAtTick,
            TicksRequired = 1,
            IsChanged = true,
        });
        db.BuildingConfigurationPlans.Add(plan);
        return plan;
    }

    [Fact]
    public async Task Foreclosure_ReturnsOfferMoney_AndDropsThePlannedChange()
    {
        await using var factory = new ApiWebApplicationFactory();
        factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var (db, owner, building, account, buyer) = await SeedAsync(scope);

        var tick = DefaultedAtTick + BuildingDestructionPhase.ForeclosureWindowTicks;
        building.IsForSale = true;
        building.AskingPrice = 900_000m;
        building.IsAdvertisingActive = true;
        db.Loans.Add(new Loan
        {
            Id = Guid.NewGuid(), LoanOfferId = Guid.NewGuid(), BorrowerCompanyId = owner.Id, BankBuildingId = building.Id,
            LenderCompanyId = buyer.Id, OriginalPrincipal = 500_000m, RemainingPrincipal = 500_000m, DurationTicks = 1440L,
            DueTick = 1440L, NextPaymentTick = 10_000L, PaymentAmount = 10_000m, TotalPayments = 10, MissedPayments = 3,
            Status = LoanStatus.Defaulted, DefaultedAtTick = DefaultedAtTick, CollateralBuildingId = building.Id,
            CollateralAppraisedValue = 1_000_000m,
        });
        var offer = AddOffer(db, building.Id, buyer, 700_000m, account.CurrencyCode);
        AddPlan(db, building.Id, tick + 2);
        (await db.GameStates.FindAsync(1))!.CurrentTick = tick;
        await db.SaveChangesAsync();
        var before = Money(db, buyer.Id);

        await CreateProcessor(scope).ProcessTickAsync();

        Assert.Equal(BuildingSaleOfferStatus.Rejected, offer.Status);
        Assert.Equal(0m, offer.EscrowAmount);
        // 700,000 back, plus the 500,000 debt the liquidation repays to the same company.
        Assert.Equal(before + 1_200_000m, Money(db, buyer.Id));
        Assert.True(await db.PlayerNotifications.AnyAsync(
            n => n.PlayerId == buyer.PlayerId && n.Type == PlayerNotificationType.BuildingOfferRejected));
        Assert.False(building.IsAdvertisingActive);

        await db.Entry(account).ReloadAsync();
        var ownerMoney = account.Balance;
        await CreateProcessor(scope).ProcessTickAsync();
        await CreateProcessor(scope).ProcessTickAsync();

        Assert.False(await db.BuildingConfigurationPlans.AsNoTracking().AnyAsync(p => p.BuildingId == building.Id));
        Assert.False(await db.BuildingUnits.AsNoTracking().AnyAsync(u => u.BuildingId == building.Id));
        await db.Entry(account).ReloadAsync();
        Assert.Equal(ownerMoney, account.Balance);
    }

    [Theory]
    [InlineData("foreclosure")]
    [InlineData("startup")]
    [InlineData("laterTick")]
    [InlineData("surplus")]
    public async Task AForeclosedBank_PaysItsCustomersBack(string when)
    {
        await using var factory = new ApiWebApplicationFactory();
        factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var (db, owner, building, account, customer) = await SeedAsync(scope);
        building.Type = BuildingType.Bank;
        building.TotalDeposits = 40_000m;
        var deposit = new BankAccount
        {
            Id = Guid.NewGuid(), AccountNumber = "9000000000000002", CurrencyCode = account.CurrencyCode, CompanyId = customer.Id,
            BankBuildingId = building.Id, DepositedAtTick = 1, Balance = 40_000m,
        };
        db.BankAccounts.Add(deposit);

        // The liquidation surplus, in an account the tick opens, pays the depositors.
        var surplus = when == "surplus";
        if (surplus)
        {
            db.BankAccounts.Remove(account);
        }

        if (when == "foreclosure" || surplus)
        {
            building.IsForSale = true;
            db.Loans.Add(new Loan
            {
                Id = Guid.NewGuid(), LoanOfferId = Guid.NewGuid(), BorrowerCompanyId = owner.Id, BankBuildingId = Guid.NewGuid(),
                LenderCompanyId = customer.Id, OriginalPrincipal = 500_000m, RemainingPrincipal = surplus ? 1_000m : 500_000m, DurationTicks = 1440L,
                DueTick = 1440L, NextPaymentTick = 10_000L, PaymentAmount = 10_000m, TotalPayments = 10, MissedPayments = 3,
                Status = LoanStatus.Defaulted, DefaultedAtTick = DefaultedAtTick, CollateralBuildingId = building.Id,
                CollateralAppraisedValue = surplus ? 200_000m : 0m,
            });
            (await db.GameStates.FindAsync(1))!.CurrentTick = DefaultedAtTick + BuildingDestructionPhase.ForeclosureWindowTicks;
            await db.SaveChangesAsync();
            await CreateProcessor(scope).ProcessTickAsync();
        }
        else if (when == "laterTick")
        {
            // The bank was destroyed, but its payout failed then.
            building.DestroyedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
            await CreateProcessor(scope).ProcessTickAsync();
        }
        else
        {
            building.DestroyedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
            await AppDbInitializer.RetireRuinSalesAsync(db);
            await AppDbInitializer.RetireRuinSalesAsync(db);
        }

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var closed = await after.BankAccounts.SingleAsync(a => a.Id == deposit.Id);
        Assert.Equal(0m, closed.Balance);
        Assert.NotNull(closed.ClosedAtUtc);
        var repaidLoan = surplus ? 1_000m : 0m;
        Assert.Equal(40_000m + repaidLoan, await after.BankAccounts.Where(a => a.CompanyId == customer.Id && a.Id != deposit.Id).SumAsync(a => a.Balance));
        // Without a surplus the owner had no cash, so the central bank lent the whole payout.
        var bank = await after.Buildings.SingleAsync(b => b.Id == building.Id);
        Assert.InRange(bank.CentralBankDebt, surplus ? 0m : 40_000m, surplus ? 0m : 40_100m);
        Assert.Equal(0m, bank.TotalDeposits);
        Assert.Equal(40_000m, await after.LedgerEntries
            .Where(e => e.CompanyId == customer.Id && e.Category == LedgerCategory.DepositWithdrawn).SumAsync(e => e.Amount));
        Assert.True(await after.PlayerNotifications.AnyAsync(n => n.PlayerId == customer.PlayerId && n.Title == "Deposit returned"));
    }

    [Fact]
    public async Task StartupRepair_ReturnsOfferMoneyOfAnEarlierRuinOnce()
    {
        await using var factory = new ApiWebApplicationFactory();
        factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var (db, _, building, account, buyer) = await SeedAsync(scope);
        building.DestroyedAtUtc = DateTime.UtcNow;
        building.IsAdvertisingActive = true;
        var offer = AddOffer(db, building.Id, buyer, 250_000m, account.CurrencyCode);
        await db.SaveChangesAsync();
        var before = Money(db, buyer.Id);

        await AppDbInitializer.RetireRuinSalesAsync(db);
        await AppDbInitializer.RetireRuinSalesAsync(db);

        Assert.Equal(BuildingSaleOfferStatus.Rejected, offer.Status);
        Assert.Equal(before + 250_000m, Money(db, buyer.Id));
        Assert.False(building.IsAdvertisingActive);
    }

    [Fact]
    public async Task ARuin_CannotBeUpgradedOrReconfigured()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var email = $"ruin-{Guid.NewGuid():N}@api.test";
        var registered = await TestHelpers.ExecuteGraphQlAsync(
            client, "mutation($i: RegisterInput!) { register(input: $i) { token player { id } } }",
            new { i = new { email, displayName = "Ruin Tester", password = "TestPass123!" } });
        var session = registered.GetProperty("data").GetProperty("register");
        var token = session.GetProperty("token").GetString()!;
        var playerId = session.GetProperty("player").GetProperty("id").GetGuid();
        Guid factoryId, unitId = Guid.NewGuid(), mediaId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var (db, company, building, _, _) = await SeedAsync(scope, playerId);
            building.DestroyedAtUtc = DateTime.UtcNow;
            factoryId = building.Id;
            db.BuildingUnits.Add(new BuildingUnit { Id = unitId, BuildingId = building.Id, UnitType = UnitType.Storage, Level = 1 });
            var media = new Building
            {
                Id = mediaId = Guid.NewGuid(), CompanyId = company.Id, CityId = building.CityId, Type = BuildingType.MediaHouse,
                Name = "Old Paper", Level = 1, DestroyedAtUtc = DateTime.UtcNow,
            };
            db.Buildings.Add(media);
            await db.SaveChangesAsync();
        }

        var attempts = new (string Mutation, object Input)[]
        {
            ("mutation($input: StoreBuildingConfigurationInput!) { storeBuildingConfiguration(input: $input) { id } }",
                new { buildingId = factoryId, units = Array.Empty<object>() }),
            ("mutation($input: ScheduleUnitUpgradeInput!) { scheduleUnitUpgrade(input: $input) { id } }", new { unitId }),
            ("mutation($input: CancelBuildingConfigurationInput!) { cancelBuildingConfiguration(input: $input) { id } }",
                new { buildingId = factoryId }),
            ("mutation($input: UpgradeMediaHouseInput!) { upgradeMediaHouse(input: $input) { id } }", new { buildingId = mediaId }),
        };
        foreach (var (mutation, input) in attempts)
        {
            var result = await TestHelpers.ExecuteGraphQlAsync(client, mutation, new { input }, token);
            Assert.Contains("BUILDING_ALREADY_DESTROYED", result.GetRawText());
        }
    }

    [Fact]
    public async Task EconomicReport_LeavesOutStockInARuin()
    {
        await using var factory = new ApiWebApplicationFactory();
        factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var (db, _, building, _, _) = await SeedAsync(scope);
        db.Inventories.RemoveRange(db.Inventories);
        building.DestroyedAtUtc = DateTime.UtcNow;
        var unit = new BuildingUnit { Id = Guid.NewGuid(), BuildingId = building.Id, UnitType = UnitType.PublicSales, Level = 1 };
        db.BuildingUnits.Add(unit);
        db.Inventories.Add(new Inventory
        {
            Id = Guid.NewGuid(), BuildingId = building.Id, BuildingUnitId = unit.Id,
            ProductTypeId = (await db.ProductTypes.OrderBy(p => p.Slug).FirstAsync()).Id, Quantity = 100m, Quality = 0.8m,
        });
        var state = (await db.GameStates.FindAsync(1))!;
        state.TaxCycleTicks = 10;
        state.CurrentTick = 9;
        await db.SaveChangesAsync();

        await CreateProcessor(scope).ProcessTickAsync();

        var report = await db.CityEconomicReports.FirstAsync(r => r.CityId == building.CityId);
        Assert.Equal(0m, report.AverageProductQuality);
    }
}
