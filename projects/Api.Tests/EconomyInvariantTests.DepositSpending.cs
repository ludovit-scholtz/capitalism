using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>Money in a bank deposit leaves it by withdrawal, not by being spent or swapped as ordinary cash.</summary>
    [Fact]
    public async Task ADeposit_IsNotOfferedSwappedOrAssignedToABuilding()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 915);
        var owner = world.Players[1];
        var deposit = NewAccount(owner.CompanyId, world.CityCurrency, 9_000_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (world.BankBuildingId, 0);
        var closed = NewAccount(owner.CompanyId, world.CityCurrency, 0m);
        closed.ClosedAtUtc = DateTime.UtcNow;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.AddRange(deposit, closed);
            // Funded, so that the swap into the deposit is refused for the deposit and not for want of money.
            (await db.BankAccounts.SingleAsync(a => a.Id == owner.AccountC)).Balance = 1_000m;
            await db.SaveChangesAsync();
        }

        var offered = (await RunAsync(client, owner.Token,
            "query($id: UUID!) { companyBankAccounts(companyId: $id) { id } }", new { id = owner.CompanyId }))
            .GetProperty("companyBankAccounts").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(owner.AccountA, offered);
        Assert.DoesNotContain(deposit.Id, offered);

        foreach (var (accountId, code) in new[] { (deposit.Id, "DEPOSIT_ACCOUNT"), (closed.Id, "ACCOUNT_CLOSED") })
        {
            var assigned = await TestHelpers.ExecuteGraphQlAsync(
                client,
                "mutation($input: AssignBuildingBankAccountInput!) { assignBuildingBankAccount(input: $input) { __typename } }",
                new { input = new { buildingId = owner.Buildings[0], bankAccountId = accountId } },
                owner.Token);
            Assert.Contains(code, DescribeError(assigned));
        }

        foreach (var (from, fromCurrency, to, toCurrency) in new[]
                 {
                     (deposit.Id, world.CityCurrency, owner.AccountC, world.ForeignCurrency),
                     (owner.AccountC, world.ForeignCurrency, deposit.Id, world.CityCurrency),
                 })
        {
            var swapped = await TestHelpers.ExecuteGraphQlAsync(
                client,
                "mutation($input: ExecuteForexSwapInput!) { executeForexSwap(input: $input) { __typename } }",
                new { input = new { fromCurrencyCode = fromCurrency, toCurrencyCode = toCurrency, amount = 100m, fromBankAccountId = from, toBankAccountId = to } },
                owner.Token);
            Assert.Contains("DEPOSIT_TRANSFER_NOT_SUPPORTED", DescribeError(swapped));
        }

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(9_000_000m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == deposit.Id)).Balance);
    }

    /// <summary>
    /// Wages a company cannot pay from its accounts are withdrawn from its deposit, with the bank paying the cash; a payment
    /// it chooses to make never is.
    /// </summary>
    [Fact]
    public async Task AnUnavoidableCharge_IsWithdrawnFromADeposit_RatherThanSuspendingTheBuilding()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 955);
        var owner = world.Players[1];
        var deposit = NewAccount(owner.CompanyId, world.CityCurrency, 1_000_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (world.BankBuildingId, 0);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.Add(deposit);
            foreach (var account in await db.BankAccounts.Where(a => a.CompanyId == owner.CompanyId).ToListAsync())
                account.Balance = 0m;
            (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).TotalDeposits = 1_000_000m;
            await db.SaveChangesAsync();
        }

        var books = await ReadBooksAsync(factory);
        await TickAsync(factory);
        await AssertEachAccountMatchesItsRowsAsync(factory, books);

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var withdrawn = -await after.LedgerEntries.AsNoTracking()
            .Where(e => e.BankAccountId == deposit.Id && e.Category == LedgerCategory.BankAccountTransferOut)
            .SumAsync(e => e.Amount);
        Assert.True(withdrawn > 0m, "the wages should have come out of the deposit");
        Assert.Equal(1_000_000m - withdrawn, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == deposit.Id)).Balance);
        Assert.False(await after.Buildings.AnyAsync(b => b.CompanyId == owner.CompanyId && b.IsSuspendedForFunds));
    }

    /// <summary>A deposit at the company's own bank covers a charge too, although the bank's cash is the company's.</summary>
    [Fact]
    public async Task ADepositAtTheCompanysOwnBank_StillCoversACharge()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 956);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var bank = await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId);
        var deposit = NewAccount(bank.CompanyId, world.CityCurrency, 1_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (bank.Id, 0);
        var ordinary = NewAccount(bank.CompanyId, world.CityCurrency, 50m);
        db.BankAccounts.Add(deposit);
        foreach (var account in await db.BankAccounts.Where(a => a.CompanyId == bank.CompanyId).ToListAsync())
            account.Balance = 0m;
        db.BankAccounts.Add(ordinary);
        await db.SaveChangesAsync();
        var debtBefore = bank.CentralBankDebt;

        await Api.Utilities.CustomerDeposits.CoverShortfallAsync(db, bank.CompanyId, 50m, 1, into: ordinary);
        await db.SaveChangesAsync();

        Assert.Equal((100m, 950m, debtBefore + 50m), (ordinary.Balance, deposit.Balance, bank.CentralBankDebt));
    }

    /// <summary>
    /// A company withdrawing from its own bank uses idle currencies before the central bank. Cents, overdrawn accounts,
    /// currencies it has buildings in and charges counted across currencies are borrowed without converting.
    /// </summary>
    [Fact]
    public async Task AnOwnBankWithdrawal_ConvertsIdleCurrenciesBeforeTheCentralBankLends()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 957);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var bank = await db.Buildings.Include(b => b.City).SingleAsync(b => b.Id == world.BankBuildingId);
        foreach (var account in await db.BankAccounts.Where(a => a.CompanyId == bank.CompanyId).ToListAsync())
            account.Balance = 0m;
        var used = await db.Buildings.Where(b => b.CompanyId == bank.CompanyId).Select(b => b.City.CurrencyCode).ToListAsync();
        var idleCurrency = new[] { "USD", "GBP", "CHF" }.First(code => code != world.CityCurrency && !used.Contains(code));
        var deposit = NewAccount(bank.CompanyId, world.CityCurrency, 1_000_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (bank.Id, 0);
        var ordinary = NewAccount(bank.CompanyId, world.CityCurrency, 0m);
        var idle = NewAccount(bank.CompanyId, idleCurrency, 1_000_000m);
        db.BankAccounts.AddRange(deposit, ordinary, idle);
        bank.TotalDeposits = 1_000_000m;
        await db.SaveChangesAsync();
        var debt = bank.CentralBankDebt;

        async Task CoverAsync(decimal shortfall, long tick, bool convert = true)
        {
            await Api.Utilities.CustomerDeposits.CoverShortfallAsync(
                db, bank.CompanyId, shortfall, tick, into: ordinary, convertOwnCurrencies: convert);
            await db.SaveChangesAsync();
        }

        await CoverAsync(5_000m, 1);
        Assert.Equal((debt, 995_000m), (bank.CentralBankDebt, deposit.Balance));
        // A source cent can be worth several target cents, and all of it arrives.
        Assert.InRange(ordinary.Balance, 5_000m, 5_001m);
        Assert.True(idle.Balance < 1_000_000m);
        var rows = await db.LedgerEntries.AsNoTracking().Where(e => e.CompanyId == bank.CompanyId).ToListAsync();
        Assert.Equal(ordinary.Balance, rows.Where(e => e.BankAccountId == ordinary.Id).Sum(e => e.Amount));
        Assert.Equal(idle.Balance - 1_000_000m, rows.Where(e => e.BankAccountId == idle.Id).Sum(e => e.Amount));

        var idleBefore = idle.Balance;
        await CoverAsync(0.05m, 2);
        await CoverAsync(5_000m, 3, convert: false);
        Assert.Equal((idleBefore, debt + 5_000.05m), (idle.Balance, bank.CentralBankDebt));

        ordinary.Balance = -500m;
        await CoverAsync(5_000m, 4);
        Assert.Equal((idleBefore, debt + 10_000.05m), (idle.Balance, bank.CentralBankDebt));

        // What the idle money does not cover is borrowed, and a loan in its currency keeps it there.
        ordinary.Balance = 0m;
        idle.Balance = idleBefore = 100m;
        await db.SaveChangesAsync();
        debt = bank.CentralBankDebt;
        await CoverAsync(500_000m, 5);
        Assert.Equal(0m, idle.Balance);
        Assert.True(bank.CentralBankDebt > debt && bank.CentralBankDebt < debt + 500_000m);

        // Money a loan is repaid in, or a supply contract is paid in, is not idle.
        idle.CurrencyCode = world.ForeignCurrency;
        idle.Balance = idleBefore = 1_000_000m;
        ordinary.Balance = 0m;
        var lenderCity = await db.Cities.OrderBy(c => c.Name).FirstAsync(c => c.CurrencyCode == world.ForeignCurrency);
        var lender = new Building
        {
            Id = Guid.NewGuid(), CompanyId = world.Players[1].CompanyId, CityId = lenderCity.Id, Type = BuildingType.Bank,
            Name = "Lender abroad", BuiltAtUtc = DateTime.UtcNow,
        };
        var loan = new Loan { Id = Guid.NewGuid(), BorrowerCompanyId = bank.CompanyId, BankBuildingId = lender.Id, Status = LoanStatus.Active };
        db.AddRange(lender, loan);
        await db.SaveChangesAsync();
        debt = bank.CentralBankDebt;
        await CoverAsync(5_000m, 6);
        Assert.Equal((idleBefore, debt + 5_000m), (idle.Balance, bank.CentralBankDebt));

        loan.Status = LoanStatus.Repaid;
        var contract = new SupplyContract
        {
            Id = Guid.NewGuid(), BuyerCompanyId = bank.CompanyId, SellerCompanyId = world.Players[1].CompanyId,
            CurrencyCode = world.ForeignCurrency, Status = SupplyContractStatus.Active,
        };
        db.Add(contract);
        ordinary.Balance = 0m;
        await db.SaveChangesAsync();
        await CoverAsync(5_000m, 7);
        Assert.Equal((idleBefore, debt + 10_000m), (idle.Balance, bank.CentralBankDebt));
        contract.Status = SupplyContractStatus.Cancelled;

        // Money in the currency of one of its own cities is left for that city's charges.
        ordinary.Balance = 0m;
        idle.CurrencyCode = world.ForeignCurrency;
        db.Buildings.Add(new Building
        {
            Id = Guid.NewGuid(), CompanyId = bank.CompanyId, Type = BuildingType.Factory, Name = "Abroad",
            CityId = (await db.Cities.FirstAsync(c => c.CurrencyCode == world.ForeignCurrency && c.Name != bank.City.Name)).Id,
            BuiltAtUtc = DateTime.UtcNow,
        });
        idle.Balance = idleBefore = 1_000_000m;
        await db.SaveChangesAsync();
        debt = bank.CentralBankDebt;
        ordinary.Balance = 0m;
        await CoverAsync(5_000m, 8);
        Assert.Equal((idleBefore, debt + 5_000m), (idle.Balance, bank.CentralBankDebt));
    }

    /// <summary>The largest balance is the deposit, but purchases are charged to the ordinary account.</summary>
    [Fact]
    public async Task TheAccountPickedForAPurchase_IsNeverADeposit()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var companyId = Guid.NewGuid();
        var ordinary = NewAccount(companyId, "EUR", 10m);
        var deposit = NewAccount(companyId, "EUR", 500m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (Guid.NewGuid(), 0);
        var baseCapital = NewAccount(companyId, "EUR", 900m);
        (baseCapital.BankBuildingId, baseCapital.IsBaseCapitalDeposit) = (Guid.NewGuid(), true);
        db.BankAccounts.AddRange(ordinary, deposit, baseCapital);
        await db.SaveChangesAsync();

        var picked = await Api.Utilities.CompanyBankingService.FindPreferredAccountAsync(db, companyId, "EUR");

        Assert.Equal(ordinary.Id, picked?.Id);
    }
}
