using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// Maintenance of 7,500 against this tick's rent into an empty account: the deposit covers only what the rent does not.
    /// </summary>
    [Theory]
    [InlineData(80, 0)]
    [InlineData(70, 500)]
    public async Task ARentedBuilding_TakesOnlyWhatTheRentDoesNotCoverFromADeposit(int occupancy, int shortfall)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 970 + occupancy);
        Guid companyId, depositId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cityId = (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).CityId;
            var (company, deposit) = await AddDepositorAsync(db, world, "Landlord");
            db.BankAccounts.Add(NewAccount(company.Id, world.CityCurrency, 0m));
            db.Buildings.Add(new Building
            {
                Id = Guid.NewGuid(), CompanyId = company.Id, CityId = cityId, Type = BuildingType.Apartment, Name = "Flats",
                TotalAreaSqm = 1_000m, PricePerSqm = 10m, OccupancyPercent = occupancy,
            });
            (companyId, depositId) = (company.Id, deposit.Id);
            await db.SaveChangesAsync();
        }

        var books = await ReadBooksAsync(factory);
        await TickAsync(factory);
        await AssertEachAccountMatchesItsRowsAsync(factory, books);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await after.LedgerEntries.AnyAsync(e => e.CompanyId == companyId && e.Category == LedgerCategory.PropertyMaintenance));
        Assert.Equal(10_000m - shortfall, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == depositId)).Balance);
    }

    /// <summary>Flats that lose 2,500 and flats that earn 2,500 on one empty account need nothing from the deposit.</summary>
    [Fact]
    public async Task RentedBuildingsOnOneAccount_AreCountedTogether()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 973);
        Guid companyId, depositId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cityId = (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).CityId;
            var (company, deposit) = await AddDepositorAsync(db, world, "Two houses");
            db.BankAccounts.Add(NewAccount(company.Id, world.CityCurrency, 0m));
            foreach (var occupancy in new[] { 50, 100 })
            {
                db.Buildings.Add(new Building
                {
                    Id = Guid.NewGuid(), CompanyId = company.Id, CityId = cityId, Type = BuildingType.Apartment,
                    Name = $"Flats {occupancy}", TotalAreaSqm = 1_000m, PricePerSqm = 10m, OccupancyPercent = occupancy,
                });
            }

            (companyId, depositId) = (company.Id, deposit.Id);
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(2, await after.LedgerEntries.CountAsync(
            e => e.CompanyId == companyId && e.Category == LedgerCategory.PropertyMaintenance));
        Assert.Equal(10_000m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == depositId)).Balance);
    }

    /// <summary>Two accounts that both fall short do not count on the same money, whichever is handled first.</summary>
    [Theory]
    [InlineData(2_500, 0)]
    [InlineData(0, 2_500)]
    public async Task RentedBuildingsOnTwoAccounts_DoNotCountTheSameMoneyTwice(int first, int second)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 974 + first);
        Guid depositId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cityId = (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).CityId;
            var (company, deposit) = await AddDepositorAsync(db, world, "Two tills");
            foreach (var balance in new decimal[] { first, second })
            {
                var account = NewAccount(company.Id, world.CityCurrency, balance);
                db.BankAccounts.Add(account);
                db.Buildings.Add(new Building
                {
                    Id = Guid.NewGuid(), CompanyId = company.Id, CityId = cityId, Type = BuildingType.Apartment,
                    Name = $"Flats {balance:F0}", TotalAreaSqm = 1_000m, PricePerSqm = 10m, OccupancyPercent = 50,
                    BankAccountId = account.Id,
                });
            }

            depositId = deposit.Id;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(7_500m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == depositId)).Balance);
    }

    /// <summary>Two empty accounts 2,500 short each and 3,000 elsewhere: only the missing 2,000 leaves the deposit.</summary>
    [Fact]
    public async Task RentedBuildings_DrawNoMoreThanTheCompanyIsShort()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 976);
        Guid depositId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cityId = (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).CityId;
            var (company, deposit) = await AddDepositorAsync(db, world, "Spare till");
            db.BankAccounts.Add(NewAccount(company.Id, world.CityCurrency, 3_000m));
            for (var index = 0; index < 2; index++)
            {
                var account = NewAccount(company.Id, world.CityCurrency, 0m);
                db.BankAccounts.Add(account);
                db.Buildings.Add(new Building
                {
                    Id = Guid.NewGuid(), CompanyId = company.Id, CityId = cityId, Type = BuildingType.Apartment,
                    Name = $"Flats {index}", TotalAreaSqm = 1_000m, PricePerSqm = 10m, OccupancyPercent = 50,
                    BankAccountId = account.Id,
                });
            }

            depositId = deposit.Id;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(8_000m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == depositId)).Balance);
    }

    /// <summary>A bank with another company's deposit stays standing.</summary>
    [Fact]
    public async Task ABankWithDeposits_CannotBeDemolished()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 977);
        string token;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bank = await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId);
            var ownerId = (await db.Companies.SingleAsync(c => c.Id == bank.CompanyId)).PlayerId;
            token = world.Players.First(p => db.Companies.Single(c => c.Id == p.CompanyId).PlayerId == ownerId).Token;
            await AddDepositorAsync(db, world, "Saver");
            await db.SaveChangesAsync();
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(client,
            "mutation($input: DestroyBuildingInput!) { destroyBuilding(input: $input) { buildingId } }",
            new { input = new { buildingId = world.BankBuildingId } }, token);

        Assert.Contains("BANK_IN_USE", result.GetRawText());
    }

    /// <summary>
    /// A closed account stays closed although the company has a deposit in its currency, unless a building there, the lack
    /// of any other everyday account or interest paid on the deposit means income would have nowhere to go.
    /// </summary>
    [Fact]
    public async Task AClosedAccount_IsNotReopenedJustForADeposit()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 971);
        Guid banksElsewhere, hasBuilding, hasNothing, earnsInterest, demolished;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cityId = (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).CityId;
            var (first, _) = await AddDepositorAsync(db, world, "Banks elsewhere");
            var (second, _) = await AddDepositorAsync(db, world, "Has a building");
            var (third, _) = await AddDepositorAsync(db, world, "Has nothing");
            var (fourth, earning) = await AddDepositorAsync(db, world, "Earns interest");
            earning.DepositInterestRatePercent = 100m;
            var (fifth, _) = await AddDepositorAsync(db, world, "Demolished its building");
            db.Buildings.Add(new Building
            {
                Id = Guid.NewGuid(), CompanyId = fifth.Id, CityId = cityId, Type = BuildingType.Apartment, Name = "Ruin",
                TotalAreaSqm = 1_000m, PricePerSqm = 10m, OccupancyPercent = 70, DestroyedAtUtc = DateTime.UtcNow,
            });
            db.BankAccounts.Add(NewAccount(fifth.Id, world.ForeignCurrency, 0m));
            var ruin = db.Buildings.Local.Single(b => b.CompanyId == fifth.Id);
            db.BuildingUnits.Add(new BuildingUnit
            {
                Id = Guid.NewGuid(), BuildingId = ruin.Id, UnitType = UnitType.Storage, GridX = 0, GridY = 0, Level = 1,
            });
            demolished = fifth.Id;
            foreach (var id in new[] { first.Id, second.Id, third.Id, fourth.Id, fifth.Id })
            {
                var closed = NewAccount(id, world.CityCurrency, 0m);
                closed.ClosedAtUtc = DateTime.UtcNow;
                db.BankAccounts.Add(closed);
            }

            db.BankAccounts.AddRange(
                NewAccount(first.Id, world.ForeignCurrency, 0m), NewAccount(second.Id, world.ForeignCurrency, 0m),
                NewAccount(fourth.Id, world.ForeignCurrency, 0m));
            db.Buildings.Add(new Building
            {
                Id = Guid.NewGuid(), CompanyId = second.Id, CityId = cityId, Type = BuildingType.Factory, Name = "Plant",
            });
            (banksElsewhere, hasBuilding, hasNothing, earnsInterest) = (first.Id, second.Id, third.Id, fourth.Id);
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        async Task<bool> HasOrdinaryAsync(Guid companyId) =>
            (await after.BankAccounts.AsNoTracking()
                .Where(a => a.CompanyId == companyId && a.ClosedAtUtc == null && a.CurrencyCode == world.CityCurrency)
                .ToListAsync()).Any(a => !a.IsBankDeposit);
        Assert.False(await HasOrdinaryAsync(banksElsewhere));
        Assert.True(await HasOrdinaryAsync(hasBuilding));
        Assert.False(await HasOrdinaryAsync(demolished));
        Assert.False(await after.LedgerEntries.AnyAsync(e => e.CompanyId == demolished
            && (e.Category == LedgerCategory.RentIncome || e.Category == LedgerCategory.PropertyMaintenance
                || e.Category == LedgerCategory.LaborCost || e.Category == LedgerCategory.EnergyCost)));
        Assert.True(await HasOrdinaryAsync(hasNothing));
        // Interest is income in the deposit's currency, so paying it opens the account again.
        Assert.True(await HasOrdinaryAsync(earnsInterest));
        Assert.True(await after.LedgerEntries.AnyAsync(
            e => e.CompanyId == earnsInterest && e.Category == LedgerCategory.DepositInterestReceived && e.Amount > 0m));
    }

    /// <summary>Rent and maintenance stay in the city's currency, also without deposits or an account left in it.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task APropertyWithoutAnAccountInItsCurrency_GetsOne_AndTheOtherCurrencyIsUntouched(
        bool withCapitalAndDeposit, bool assignedToClosedAccount)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 978);
        Guid companyId, foreignId, closedId, buildingId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cityId = (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).CityId;
            companyId = (await db.Companies.SingleAsync(c => c.Id == world.Players[0].CompanyId)).Id;
            db.BankAccounts.RemoveRange(db.BankAccounts.Where(a => a.CompanyId == companyId && a.CurrencyCode == world.CityCurrency && a.BankBuildingId == null));
            var foreign = NewAccount(companyId, world.ForeignCurrency, 5_000m);
            var closed = NewAccount(companyId, world.CityCurrency, 0m);
            closed.ClosedAtUtc = DateTime.UtcNow;
            db.BankAccounts.AddRange(foreign, closed);
            if (withCapitalAndDeposit)
            {
                // Customers' money must stay untouched, and the bank's capital is not what pays then.
                var deposit = NewAccount(companyId, world.CityCurrency, 2_000m);
                (deposit.BankBuildingId, deposit.DepositedAtTick) = (world.BankBuildingId, 0);
                db.BankAccounts.Add(deposit);
                var capital = NewAccount(companyId, world.CityCurrency, 1_000_000m);
                (capital.BankBuildingId, capital.IsBaseCapitalDeposit) = (world.BankBuildingId, true);
                db.BankAccounts.Add(capital);
            }
            var building = new Building
            {
                Id = Guid.NewGuid(), CompanyId = companyId, CityId = cityId, Type = BuildingType.Apartment, Name = "Flats",
                TotalAreaSqm = 1_000m, PricePerSqm = 10m, OccupancyPercent = 70, BankAccountId = assignedToClosedAccount ? closed.Id : null,
            };
            db.Buildings.Add(building);
            (foreignId, closedId, buildingId) = (foreign.Id, closed.Id, building.Id);
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await after.LedgerEntries.AsNoTracking().Where(e => e.BuildingId == buildingId
            && (e.Category == LedgerCategory.RentIncome || e.Category == LedgerCategory.PropertyMaintenance)).ToListAsync();
        Assert.NotEmpty(rows);
        var paying = await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == rows[0].BankAccountId);
        Assert.Equal(world.CityCurrency, paying.CurrencyCode);
        Assert.Null(paying.ClosedAtUtc);
        Assert.False(paying.IsBankDeposit);
        Assert.Single(await after.BankAccounts.AsNoTracking().Where(a => a.CompanyId == companyId
            && a.CurrencyCode == world.CityCurrency && a.ClosedAtUtc == null && a.DepositedAtTick == null && !a.IsBaseCapitalDeposit).ToListAsync());
        Assert.All(rows, row => Assert.Equal(paying.Id, row.BankAccountId));
        Assert.Equal(assignedToClosedAccount ? paying.Id : (Guid?)null,
            (await after.Buildings.AsNoTracking().SingleAsync(b => b.Id == buildingId)).BankAccountId);
        Assert.Equal(5_000m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == foreignId)).Balance);
        Assert.Equal(0m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == closedId)).Balance);
    }

    /// <summary>An instalment opens the lender's closed account rather than reaching no account.</summary>
    [Fact]
    public async Task ALoanInstalment_OpensTheLendersClosedAccount()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 972);
        Guid lenderId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var (lender, _) = await AddDepositorAsync(db, world, "Former banker");
            var closed = NewAccount(lender.Id, world.CityCurrency, 0m);
            closed.ClosedAtUtc = DateTime.UtcNow;
            db.BankAccounts.AddRange(closed, NewAccount(lender.Id, world.ForeignCurrency, 0m));
            var offer = new LoanOffer
            {
                Id = Guid.NewGuid(), BankBuildingId = world.BankBuildingId, LenderCompanyId = lender.Id,
                AnnualInterestRatePercent = 10m, MaxPrincipalPerLoan = 1_000m, TotalCapacity = 1_000m, DurationTicks = 100,
            };
            db.LoanOffers.Add(offer);
            db.Loans.Add(new Loan
            {
                Id = Guid.NewGuid(), LoanOfferId = offer.Id, BankBuildingId = world.BankBuildingId, LenderCompanyId = lender.Id,
                BorrowerCompanyId = world.Players[2].CompanyId, OriginalPrincipal = 1_000m, RemainingPrincipal = 1_000m,
                AnnualInterestRatePercent = 10m, DurationTicks = 100, TotalPayments = 10, PaymentAmount = 100m,
                Status = LoanStatus.Active, NextPaymentTick = 0,
            });
            lenderId = lender.Id;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var received = (await after.BankAccounts.AsNoTracking()
                .Where(a => a.CompanyId == lenderId && a.CurrencyCode == world.CityCurrency && a.ClosedAtUtc == null)
                .ToListAsync()).Where(a => !a.IsBankDeposit).Sum(a => a.Balance);
        Assert.True(received >= 100m, $"the instalment should have reached an account, got {received}");
    }

    /// <summary>A company of the second player's with 10,000 deposited at the seeded bank and no other account yet.</summary>
    private static async Task<(Company Company, BankAccount Deposit)> AddDepositorAsync(AppDbContext db, World world, string name)
    {
        var playerId = (await db.Companies.SingleAsync(c => c.Id == world.Players[1].CompanyId)).PlayerId;
        var company = new Company { Id = Guid.NewGuid(), PlayerId = playerId, Name = name };
        var deposit = NewAccount(company.Id, world.CityCurrency, 10_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (world.BankBuildingId, 0);
        db.Companies.Add(company);
        db.BankAccounts.Add(deposit);
        (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).TotalDeposits += 10_000m;
        return (company, deposit);
    }
}
