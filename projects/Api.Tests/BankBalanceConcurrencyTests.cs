using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

public sealed class BankBalanceConcurrencyTests
{
    private readonly DbContextOptions<AppDbContext> _options = new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase($"balances-{Guid.NewGuid()}")
        .Options;

    private async Task<Guid> SeedAccountAsync(decimal balance)
    {
        await using var db = new AppDbContext(_options);
        var account = new BankAccount { Id = Guid.NewGuid(), AccountNumber = "1", CurrencyCode = "USD", Balance = balance };
        db.BankAccounts.Add(account);
        await db.SaveChangesAsync();
        return account.Id;
    }

    private async Task<BankAccount> ReadAsync(Guid id)
    {
        await using var db = new AppDbContext(_options);
        return await db.BankAccounts.AsNoTracking().SingleAsync(account => account.Id == id);
    }

    [Fact]
    public async Task SecondWriteFromTheSameBalance_IsRefused()
    {
        var id = await SeedAccountAsync(100m);
        await using var first = new AppDbContext(_options);
        await using var second = new AppDbContext(_options);
        var seenByFirst = await first.BankAccounts.SingleAsync(account => account.Id == id);
        var seenBySecond = await second.BankAccounts.SingleAsync(account => account.Id == id);

        seenByFirst.Balance -= 60m;
        await first.SaveChangesAsync();
        seenBySecond.Balance -= 70m;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
        Assert.Equal(40m, (await ReadAsync(id)).Balance);
    }

    [Fact]
    public async Task TickSave_AddsItsChangeToWhatWasWrittenMeanwhile()
    {
        var paid = await SeedAccountAsync(100m);
        var untouched = await SeedAccountAsync(100m);
        await using var tick = new AppDbContext(_options);
        var accounts = await tick.BankAccounts.ToDictionaryAsync(account => account.Id);

        await using (var player = new AppDbContext(_options))
        {
            var account = await player.BankAccounts.SingleAsync(candidate => candidate.Id == paid);
            account.Balance += 50m;
            account.AlertMinBalanceThreshold = 5m;
            await player.SaveChangesAsync();
        }

        accounts[paid].Balance -= 30m;
        accounts[untouched].Balance += 7m;
        await BalanceMergingSave.SaveAsync(tick, CancellationToken.None);

        var merged = await ReadAsync(paid);
        Assert.Equal(120m, merged.Balance);
        Assert.Equal(5m, merged.AlertMinBalanceThreshold);
        Assert.Equal(107m, (await ReadAsync(untouched)).Balance);
    }

    [Fact]
    public async Task TickSave_DoesNotPayIntoAnAccountClosedMeanwhile()
    {
        var id = await SeedAccountAsync(0m);
        await using var tick = new AppDbContext(_options);
        var held = await tick.BankAccounts.SingleAsync(account => account.Id == id);

        await using (var player = new AppDbContext(_options))
        {
            var account = await player.BankAccounts.SingleAsync(candidate => candidate.Id == id);
            account.ClosedAtUtc = DateTime.UtcNow;
            account.ConcurrencyToken = Guid.NewGuid();
            await player.SaveChangesAsync();
        }

        held.Balance += 25m;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => BalanceMergingSave.SaveAsync(tick, CancellationToken.None));
        Assert.Equal(0m, (await ReadAsync(id)).Balance);
    }

    private async Task<Guid> SeedBankAsync()
    {
        await using var db = new AppDbContext(_options);
        var bank = new Building { Id = Guid.NewGuid(), Name = "Bank", Type = BuildingType.Bank, TotalDeposits = 100m };
        db.Buildings.Add(bank);
        await db.SaveChangesAsync();
        return bank.Id;
    }

    /// <summary>A sale when a buyer is given, otherwise a change that keeps the owner, such as a pledge.</summary>
    private async Task ChangeBankAsync(Guid bankId, Guid? buyerId = null)
    {
        await using var db = new AppDbContext(_options);
        var bank = await db.Buildings.SingleAsync(building => building.Id == bankId);
        (bank.CompanyId, bank.ConcurrencyToken, bank.TotalDeposits) = (buyerId ?? bank.CompanyId, Guid.NewGuid(), 140m);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task TickSave_AddsItsChangeToABankPledgedMeanwhile()
    {
        var bankId = await SeedBankAsync();
        await using var tick = new AppDbContext(_options);
        var held = await tick.Buildings.SingleAsync(building => building.Id == bankId);
        await ChangeBankAsync(bankId);

        held.TotalDeposits += 3m;
        held.CentralBankDebt += 2m;
        await BalanceMergingSave.SaveAsync(tick, CancellationToken.None);

        await using var db = new AppDbContext(_options);
        var bank = await db.Buildings.AsNoTracking().SingleAsync(building => building.Id == bankId);
        Assert.Equal((143m, 2m), (bank.TotalDeposits, bank.CentralBankDebt));
    }

    [Fact]
    public async Task TickSave_DoesNotMoveOneOwnersResultToTheBuyer()
    {
        var bankId = await SeedBankAsync();
        await using var tick = new AppDbContext(_options);
        var held = await tick.Buildings.SingleAsync(building => building.Id == bankId);
        await ChangeBankAsync(bankId, Guid.NewGuid());

        held.CentralBankDebt -= 2m;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => BalanceMergingSave.SaveAsync(tick, CancellationToken.None));
    }

    [Fact]
    public async Task TickSave_DoesNotMergeOtherChangesToABuilding()
    {
        var bankId = await SeedBankAsync();
        await using var tick = new AppDbContext(_options);
        var held = await tick.Buildings.SingleAsync(building => building.Id == bankId);
        await ChangeBankAsync(bankId);

        held.TotalDeposits += 3m;
        held.Name = "Renamed by the tick";

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => BalanceMergingSave.SaveAsync(tick, CancellationToken.None));
    }
}
