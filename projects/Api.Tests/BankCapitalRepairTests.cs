using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Api.Tests;

/// <summary>The startup repair of banks opened with the wrong base capital.</summary>
public sealed class BankCapitalRepairTests
{
    private static AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase($"bank-capital-{Guid.NewGuid():N}").Options);

    private static (Company Company, Building Bank) AddBank(
        AppDbContext db, string currency, decimal? capital, bool governmentOwned = false)
    {
        var company = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Bank Co" };
        var bank = new Building
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, CityId = Guid.NewGuid(), Type = BuildingType.Bank, Name = "Bank",
            BaseCapitalDeposited = true, IsGovernmentOwned = governmentOwned, TotalDeposits = capital ?? 5_000m,
        };
        db.AddRange(company, bank);
        if (capital is decimal amount)
        {
            db.Add(Account(company.Id, currency, amount, bank.Id, isCapital: true));
        }

        return (company, bank);
    }

    private static BankAccount Account(Guid companyId, string currency, decimal balance, Guid? bankId = null, bool isCapital = false) => new()
    {
        Id = Guid.NewGuid(), CompanyId = companyId, BankBuildingId = bankId, CurrencyCode = currency, Balance = balance,
        IsBaseCapitalDeposit = isCapital, DepositedAtTick = bankId is null ? null : 0, AccountNumber = Guid.NewGuid().ToString("N")[..16],
    };

    [Fact]
    public async Task FlatCapitalAboveTheRequirement_ReturnsTheExcessOnce()
    {
        await using var db = CreateDb();
        var (company, bank) = AddBank(db, "GBP", 10_000_000m);
        var ordinary = Account(company.Id, "GBP", 100m);
        db.Add(ordinary);
        await db.SaveChangesAsync();

        await AppDbInitializer.RepairBankBaseCapitalAsync(db);
        await AppDbInitializer.RepairBankBaseCapitalAsync(db);

        Assert.Equal(1_400_100m, (await db.BankAccounts.SingleAsync(a => a.Id == ordinary.Id)).Balance);
        Assert.Equal(8_600_000m, (await db.BankAccounts.SingleAsync(a => a.IsBaseCapitalDeposit)).Balance);
        Assert.Equal(8_600_000m, (await db.Buildings.SingleAsync(b => b.Id == bank.Id)).TotalDeposits);
        var rows = await db.LedgerEntries.Where(e => e.CompanyId == company.Id).ToListAsync();
        Assert.Equal([-1_400_000m, 1_400_000m], rows.Select(row => row.Amount).Order());
    }

    [Theory]
    [InlineData("CZK", 10_000_000, false)] // paid less than the city requires: kept
    [InlineData("EUR", 10_000_000, false)]
    [InlineData("GBP", 9_000_000, false)] // no longer the flat payment
    [InlineData("GBP", 10_000_000, true)] // the government's own bank
    public async Task OtherCapital_IsLeftAlone(string currency, int capital, bool governmentOwned)
    {
        await using var db = CreateDb();
        var (_, bank) = AddBank(db, currency, capital, governmentOwned);
        await db.SaveChangesAsync();

        await AppDbInitializer.RepairBankBaseCapitalAsync(db);

        Assert.Equal(capital, (await db.BankAccounts.SingleAsync(a => a.IsBaseCapitalDeposit)).Balance);
        var after = await db.Buildings.SingleAsync(b => b.Id == bank.Id);
        Assert.True(after.BaseCapitalDeposited);
        Assert.Empty(db.LedgerEntries);
        Assert.Empty(db.PlayerNotifications);
    }

    [Fact]
    public async Task BoughtBank_IsNotClosedWhenTheSellersCapitalRowIsGone()
    {
        await using var db = CreateDb();
        var (company, bank) = AddBank(db, "EUR", capital: null);
        db.Add(new BuildingSaleOffer
        {
            Id = Guid.NewGuid(), BuildingId = bank.Id, BuyerCompanyId = company.Id, BuyerPlayerId = company.PlayerId,
            Status = BuildingSaleOfferStatus.Accepted,
        });
        await db.SaveChangesAsync();

        await AppDbInitializer.RepairBankBaseCapitalAsync(db);

        Assert.True((await db.Buildings.SingleAsync(b => b.Id == bank.Id)).BaseCapitalDeposited);
        Assert.Empty(db.PlayerNotifications);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedBank_CanChangeItsRateOnlyWhileItHasCustomers(bool hasCustomer)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var registered = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token } }",
            new { input = new { email = $"closed-{Guid.NewGuid():N}@example.com", displayName = "Banker", password = "TestPass123!" } });
        var token = registered.GetProperty("data").GetProperty("register").GetProperty("token").GetString()!;
        var me = await TestHelpers.ExecuteGraphQlAsync(client, "{ me { id } }", token: token);
        var playerId = me.GetProperty("data").GetProperty("me").GetProperty("id").GetGuid();

        Guid bankId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var city = await db.Cities.FirstAsync(c => c.Name == "Bratislava");
            var (company, bank) = AddBank(db, "EUR", capital: null);
            company.PlayerId = playerId;
            bank.CityId = city.Id;
            bank.BaseCapitalDeposited = false;
            if (hasCustomer)
            {
                db.Add(Account(Guid.NewGuid(), "EUR", 5_000m, bank.Id));
            }

            await db.SaveChangesAsync();
            bankId = bank.Id;
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: UpdateBankDepositRateInput!) { updateBankDepositRate(input: $input) { pendingDepositInterestRatePercent } }",
            new { input = new { bankBuildingId = bankId, newRatePercent = 0m } },
            token);

        if (hasCustomer)
        {
            Assert.False(result.TryGetProperty("errors", out var errors), errors.ToString());
            // The tick still applies the rate and keeps charging the debt of a closed bank.
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Buildings.SingleAsync(b => b.Id == bankId)).CentralBankDebt = 1_000_000m;
            var state = await db.GameStates.SingleAsync();
            state.CurrentTick += 100;
            await db.SaveChangesAsync();
            var processor = new TickProcessor(
                db, scope.ServiceProvider.GetServices<ITickPhase>(), scope.ServiceProvider.GetRequiredService<ILogger<TickProcessor>>());
            await processor.ProcessTickAsync();
            var after = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == bankId);
            Assert.Equal(0m, after.DepositInterestRatePercent);
            Assert.True(after.CentralBankDebt > 1_000_000m);
            return;
        }

        Assert.Equal("BANK_NOT_ACTIVATED", result.GetProperty("errors")[0].GetProperty("extensions").GetProperty("code").GetString());
    }

    [Fact]
    public async Task BankWithoutCapital_ClosesForNewBusinessAndKeepsDeposits()
    {
        await using var db = CreateDb();
        var (company, bank) = AddBank(db, "EUR", capital: null);
        var customer = Account(Guid.NewGuid(), "EUR", 5_000m, bank.Id);
        db.Add(customer);
        var (_, governmentBank) = AddBank(db, "EUR", capital: null, governmentOwned: true);
        await db.SaveChangesAsync();

        await AppDbInitializer.RepairBankBaseCapitalAsync(db);
        await AppDbInitializer.RepairBankBaseCapitalAsync(db);

        Assert.False((await db.Buildings.SingleAsync(b => b.Id == bank.Id)).BaseCapitalDeposited);
        Assert.True((await db.Buildings.SingleAsync(b => b.Id == governmentBank.Id)).BaseCapitalDeposited);
        Assert.Equal(5_000m, (await db.BankAccounts.SingleAsync(a => a.Id == customer.Id)).Balance);
        Assert.Equal(company.PlayerId, (await db.PlayerNotifications.SingleAsync()).PlayerId);
    }
}
