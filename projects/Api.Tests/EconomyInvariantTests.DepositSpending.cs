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
    /// A company withdrawing from its own bank uses its other currencies before the central bank, and converts enough at once
    /// that the next few shortfalls need no forex rows. A charge counted across currencies converts nothing.
    /// </summary>
    [Fact]
    public async Task AnOwnBankWithdrawal_ConvertsOtherCurrenciesBeforeTheCentralBankLends()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 957);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var bank = await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId);
        foreach (var account in await db.BankAccounts.Where(a => a.CompanyId == bank.CompanyId).ToListAsync())
            account.Balance = 0m;
        var deposit = NewAccount(bank.CompanyId, world.CityCurrency, 1_000_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (bank.Id, 0);
        var ordinary = NewAccount(bank.CompanyId, world.CityCurrency, 0m);
        var foreign = NewAccount(bank.CompanyId, world.ForeignCurrency, 1_000_000m);
        db.BankAccounts.AddRange(deposit, ordinary, foreign);
        bank.TotalDeposits = 1_000_000m;
        await db.SaveChangesAsync();
        var debtBefore = bank.CentralBankDebt;

        await Api.Utilities.CustomerDeposits.CoverShortfallAsync(
            db, bank.CompanyId, 0.05m, 1, into: ordinary, convertOwnCurrencies: true);
        await db.SaveChangesAsync();

        Assert.Equal(debtBefore, bank.CentralBankDebt);
        Assert.True(foreign.Balance < 1_000_000m);
        Assert.True(ordinary.Balance > 1m, "a batch should arrive, not the few cents alone");
        Assert.Equal(1_000_000m - ordinary.Balance, deposit.Balance);
        var rows = await db.LedgerEntries.AsNoTracking().Where(e => e.CompanyId == bank.CompanyId).ToListAsync();
        foreach (var account in new[] { ordinary, foreign })
            Assert.Equal(account.Balance - (account == foreign ? 1_000_000m : 0m), rows.Where(e => e.BankAccountId == account.Id).Sum(e => e.Amount));

        var foreignBefore = foreign.Balance;
        await Api.Utilities.CustomerDeposits.CoverShortfallAsync(db, bank.CompanyId, 500m, 2, into: ordinary);
        await db.SaveChangesAsync();

        Assert.Equal(foreignBefore, foreign.Balance);
        Assert.Equal(debtBefore + 500m, bank.CentralBankDebt);

        // An account left overdrawn by a charge takes the converted money first, so that much more is converted.
        ordinary.Balance = -500m;
        var depositBefore = deposit.Balance;
        var debt = bank.CentralBankDebt;
        foreignBefore = foreign.Balance;
        await Api.Utilities.CustomerDeposits.CoverShortfallAsync(
            db, bank.CompanyId, 80m, 3, into: ordinary, convertOwnCurrencies: true);
        await db.SaveChangesAsync();

        var arrived = -(await db.LedgerEntries.AsNoTracking()
            .Where(e => e.BankAccountId == foreign.Id && e.RecordedAtTick == 3).SumAsync(e => e.Amount));
        Assert.True(arrived > 0m && foreign.Balance < foreignBefore);
        Assert.True(deposit.Balance <= depositBefore - 80m, "the whole batch beyond the overdraft is paid out");
        Assert.Equal(debt, bank.CentralBankDebt);
        Assert.True(ordinary.Balance >= 80m);
        var tickRows = await db.LedgerEntries.AsNoTracking()
            .Where(e => e.BankAccountId == ordinary.Id && e.RecordedAtTick == 3).SumAsync(e => e.Amount);
        Assert.Equal(ordinary.Balance - -500m, tickRows);

        // What the other account spent on running costs lately stays there for its next charges.
        db.LedgerEntries.Add(new LedgerEntry
        {
            Id = Guid.NewGuid(), CompanyId = bank.CompanyId, BankAccountId = foreign.Id, Category = LedgerCategory.LaborCost,
            Amount = -foreign.Balance, RecordedAtTick = 3, Description = "wages", RecordedAtUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();
        foreignBefore = foreign.Balance;
        debt = bank.CentralBankDebt;
        await Api.Utilities.CustomerDeposits.CoverShortfallAsync(
            db, bank.CompanyId, 80m, 4, into: ordinary, convertOwnCurrencies: true);
        await db.SaveChangesAsync();

        Assert.Equal((foreignBefore, debt + 80m), (foreign.Balance, bank.CentralBankDebt));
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
