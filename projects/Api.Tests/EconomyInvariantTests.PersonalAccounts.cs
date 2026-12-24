using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    [Fact]
    public async Task Checker_DetectsMoneyMintedOrBurnedOnAPersonalAccount()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var personal = NewAccount(null, "EUR", 500m);
        personal.PlayerId = Guid.NewGuid();
        var gone = NewAccount(null, "EUR", 10m);
        gone.PlayerId = Guid.NewGuid();
        db.BankAccounts.AddRange(personal, gone);
        await db.SaveChangesAsync();
        var baseline = await EconomyInvariantChecker.TakeSnapshotAsync(db);
        Assert.Empty(await EconomyInvariantChecker.CheckPersonalConservationAsync(db, baseline));

        personal.Balance += 1m; // money appears in a player's pocket without any record
        db.BankAccounts.Remove(gone);
        var created = NewAccount(null, "EUR", 5m);
        created.PlayerId = Guid.NewGuid();
        db.BankAccounts.Add(created);
        await db.SaveChangesAsync();

        // The full invariant run (not only the single check) reports all three.
        var all = await EconomyInvariantChecker.CheckAllAsync(db, baseline);
        Assert.Contains(all, v => v.StartsWith("PERSONAL_ACCOUNT_REMOVED") && v.Contains(gone.Id.ToString()));
        foreach (var playerId in new[] { personal.PlayerId, gone.PlayerId, created.PlayerId })
        {
            Assert.Contains(all, v => v.StartsWith("PERSONAL_MONEY_NOT_CONSERVED") && v.Contains(playerId.ToString()!));
        }
    }

    [Fact]
    public async Task Checker_ExplainsPersonalMoneyByTradeAndDividendRecords()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var account = NewAccount(null, "USD", 1_000m);
        account.PlayerId = Guid.NewGuid();
        db.BankAccounts.Add(account);
        await db.SaveChangesAsync();
        var baseline = await EconomyInvariantChecker.TakeSnapshotAsync(db);

        account.Balance += -100m + 40m + 7m;
        db.PersonTradeRecords.AddRange(
            new PersonTradeRecord { Id = Guid.NewGuid(), PlayerId = account.PlayerId.Value, CompanyId = Guid.NewGuid(), Direction = "BUY", TotalValue = 100m },
            new PersonTradeRecord { Id = Guid.NewGuid(), PlayerId = account.PlayerId.Value, CompanyId = Guid.NewGuid(), Direction = "SELL", TotalValue = 40m });
        db.DividendPayments.Add(new DividendPayment { Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), RecipientPlayerId = account.PlayerId, TotalAmount = 7m });
        await db.SaveChangesAsync();

        Assert.Empty(await EconomyInvariantChecker.CheckPersonalConservationAsync(db, baseline));

        // A record with no matching money: a dividend for a player who has no account and was never credited.
        var unpaid = Guid.NewGuid();
        db.DividendPayments.Add(new DividendPayment { Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), RecipientPlayerId = unpaid, TotalAmount = 5m });
        await db.SaveChangesAsync();

        var violations = await EconomyInvariantChecker.CheckPersonalConservationAsync(db, baseline);

        Assert.Contains(violations, v => v.StartsWith("PERSONAL_MONEY_NOT_CONSERVED") && v.Contains(unpaid.ToString()));
    }

    // The database has a unique index on (PlayerId, CurrencyCode) that EF InMemory does not enforce, so these rows exist
    // only to drive the checker's branches; they do not show that the game can create this arrangement.
    [Fact]
    public async Task Checker_AllowsDepositAndClosedAccountsBesideTheWallet()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var playerId = Guid.NewGuid();
        var wallet = NewAccount(null, "EUR", 0m);
        var deposit = NewAccount(null, "EUR", 0m);
        deposit.BankBuildingId = Guid.NewGuid();
        var closed = NewAccount(null, "EUR", 0m);
        closed.ClosedAtUtc = DateTime.UtcNow;
        wallet.PlayerId = deposit.PlayerId = closed.PlayerId = playerId;
        db.BankAccounts.AddRange(wallet, deposit, closed);
        await db.SaveChangesAsync();
        var baseline = await EconomyInvariantChecker.TakeSnapshotAsync(db);

        Assert.Empty(await EconomyInvariantChecker.CheckPersonalConservationAsync(db, baseline));

        // Money slipping from the wallet into the closed account keeps the player's total but must still be reported.
        wallet.Balance -= 2m;
        closed.Balance += 2m;
        await db.SaveChangesAsync();

        var violations = await EconomyInvariantChecker.CheckPersonalConservationAsync(db, baseline);

        Assert.Contains(violations, v => v.StartsWith("PERSONAL_DEPOSIT_OR_CLOSED_CHANGED") && v.Contains(closed.Id.ToString()));

        // A deposit account is frozen the same way.
        wallet.Balance -= 1m;
        deposit.Balance += 1m;
        await db.SaveChangesAsync();
        violations = await EconomyInvariantChecker.CheckPersonalConservationAsync(db, baseline);
        Assert.Contains(violations, v => v.StartsWith("PERSONAL_DEPOSIT_OR_CLOSED_CHANGED") && v.Contains(deposit.Id.ToString()));

        // The same leak into a parked account that did not exist at the baseline.
        var late = NewAccount(null, "EUR", 1m);
        late.PlayerId = playerId;
        late.ClosedAtUtc = DateTime.UtcNow;
        db.BankAccounts.Add(late);
        wallet.Balance -= 1m;
        await db.SaveChangesAsync();

        violations = await EconomyInvariantChecker.CheckPersonalConservationAsync(db, baseline);

        Assert.Contains(violations, v => v.StartsWith("PERSONAL_DEPOSIT_OR_CLOSED_CHANGED") && v.Contains(late.Id.ToString()));
    }

    [Fact]
    public async Task Checker_DetectsChangedGovernmentAndOwnerlessAccounts()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var government = NewAccount(null, "EUR", 0m);
        government.IsGovernmentAccount = true;
        db.BankAccounts.Add(government);
        await db.SaveChangesAsync();
        var baseline = await EconomyInvariantChecker.TakeSnapshotAsync(db);

        government.Balance += 3m;
        var ownerless = NewAccount(null, "EUR", 9m);
        db.BankAccounts.Add(ownerless);
        await db.SaveChangesAsync();

        var all = await EconomyInvariantChecker.CheckAllAsync(db, baseline);

        Assert.Contains(all, v => v.StartsWith("GOVERNMENT_ACCOUNT_CHANGED") && v.Contains(government.Id.ToString()));
        Assert.Contains(all, v => v.StartsWith("OWNERLESS_ACCOUNT") && v.Contains(ownerless.Id.ToString()));
    }

    [Fact]
    public async Task Checker_DetectsDuplicatePersonalAndCreatedOrRemovedGovernmentAccounts()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var personal = NewAccount(null, "EUR", 0m);
        personal.PlayerId = Guid.NewGuid();
        var removed = NewAccount(null, "EUR", 0m);
        removed.IsGovernmentAccount = true;
        db.BankAccounts.AddRange(personal, removed);
        await db.SaveChangesAsync();
        var baseline = await EconomyInvariantChecker.TakeSnapshotAsync(db);

        var duplicate = NewAccount(null, "EUR", 0m);
        duplicate.PlayerId = personal.PlayerId;
        var created = NewAccount(null, "EUR", 0m);
        created.IsGovernmentAccount = true;
        db.BankAccounts.AddRange(duplicate, created);
        db.BankAccounts.Remove(removed);
        await db.SaveChangesAsync();

        var all = await EconomyInvariantChecker.CheckAllAsync(db, baseline);

        Assert.Contains(all, v => v.StartsWith("PERSONAL_ACCOUNT_DUPLICATE") && v.Contains(personal.PlayerId.ToString()!));
        Assert.Contains(all, v => v.StartsWith("GOVERNMENT_ACCOUNT_CREATED") && v.Contains(created.Id.ToString()));
        Assert.Contains(all, v => v.StartsWith("GOVERNMENT_ACCOUNT_REMOVED") && v.Contains(removed.Id.ToString()));
    }
}
