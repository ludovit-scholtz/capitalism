using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// A company earns interest on a deposit at another company's bank and then withdraws it, while the bank can pay all,
    /// part or none of it itself, so that the central bank has to step in: every statement must still match its balance.
    /// </summary>
    [Theory]
    [InlineData(1_000_000)]
    [InlineData(20_000)]
    [InlineData(0)]
    public async Task DepositInterestAndWithdrawal_KeepInvariants(int bankCash)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 909);
        var (bankOwner, depositor) = (world.Players[0], world.Players[1]);
        var foreignCash = bankCash == 0 ? 1_000m : 7_000m;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var account in await db.BankAccounts.Where(a => a.CompanyId == bankOwner.CompanyId).ToListAsync())
            {
                account.Balance = bankCash;
            }

            var bank = await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId);
            (bank.DepositInterestRatePercent, bank.BaseCapitalDeposited) = (10m, true);
            await db.SaveChangesAsync();
        }

        EconomySnapshot baseline;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            baseline = await EconomyInvariantChecker.TakeSnapshotAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }

        var totalBefore = await TotalDepositsAsync(factory, world.BankBuildingId);
        var books = await ReadBooksAsync(factory);
        var opened = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: OpenBankAccountInput!) { openBankAccount(input: $input) { id } }",
            new { input = new { bankBuildingId = world.BankBuildingId, depositorCompanyId = depositor.CompanyId, amount = 50_000m } },
            depositor.Token);
        Assert.Null(DescribeError(opened));
        var depositId = opened.GetProperty("data").GetProperty("openBankAccount").GetProperty("id").GetGuid();
        await AssertInvariantsAsync(factory, baseline, 909, 0);
        await AssertEachAccountMatchesItsRowsAsync(factory, books);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // The bank's cash is set after the deposit arrived, then the books are opened again.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var owned = await db.BankAccounts.Where(a => a.CompanyId == bankOwner.CompanyId).ToListAsync();
            owned.ForEach(account => account.Balance = 0m);
            owned.First(account => account.CurrencyCode == world.CityCurrency).Balance = bankCash;
            // A second account in the same currency, so that one payment can take money from both.
            db.BankAccounts.Add(new BankAccount
            {
                Id = Guid.NewGuid(), CompanyId = bankOwner.CompanyId, CurrencyCode = world.CityCurrency,
                Balance = bankCash == 20_000 ? 10_000m : 0m, AccountNumber = "7777777777777777", CreatedAtUtc = DateTime.UtcNow,
            });
            // Cash in another currency is converted and used before the central bank is asked (#764).
            // With no city cash it is too little, so the central bank still has to lend.
            owned.First(account => account.CurrencyCode == world.ForeignCurrency).Balance = foreignCash;
            var bank = await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId);
            // An older central bank debt, so that unpaid interest on it is booked too.
            bank.CentralBankDebt = bankCash == 0 ? 1_000_000m : 0m;
            await db.SaveChangesAsync();
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            baseline = await EconomyInvariantChecker.TakeSnapshotAsync(db);
        }

        books = await ReadBooksAsync(factory);
        for (var tick = 1; tick <= 3; tick++)
        {
            await TickAsync(factory);
            await AssertInvariantsAsync(factory, baseline, 909, tick);
        }

        // Interest lands in the depositor's ordinary account. Rows of other tick phases are not all filed under an account.
        Guid receivingId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            receivingId = (await db.LedgerEntries.AsNoTracking()
                .FirstAsync(e => e.CompanyId == depositor.CompanyId && e.Category == LedgerCategory.DepositInterestReceived))
                .BankAccountId!.Value;
            Assert.NotEqual(depositId, receivingId);
        }

        await AssertEachAccountMatchesItsRowsAsync(factory, books, receivingId);
        books = await ReadBooksAsync(factory);

        decimal deposit;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            deposit = (await db.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == depositId)).Balance;
            // The deposit keeps the principal: interest was paid out once, not added for the bank to pay again.
            Assert.Equal(50_000m, deposit);
        }

        Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: CloseBankAccountInput!) { closeBankAccount(input: $input) { id } }",
            new { input = new { depositId, amount = deposit } },
            depositor.Token)));
        await AssertInvariantsAsync(factory, baseline, 909, 4);
        await AssertEachAccountMatchesItsRowsAsync(factory, books);
        // What was deposited has all left again.
        Assert.Equal(totalBefore, await TotalDepositsAsync(factory, world.BankBuildingId));

        await using var verify = factory.Services.CreateAsyncScope();
        // The emptied deposit is closed: listed only when asked for, so that its statement can still be opened.
        foreach (var (arguments, listed) in new[] { ("", false), ("(includeClosed: true)", true) })
        {
            var mine = await TestHelpers.ExecuteGraphQlAsync(
                client, $"{{ myBankAccounts{arguments} {{ id isClosed }} }}", null, depositor.Token);
            Assert.Equal(listed, mine.GetProperty("data").GetProperty("myBankAccounts").EnumerateArray()
                .Any(a => a.GetProperty("id").GetGuid() == depositId && a.GetProperty("isClosed").GetBoolean()));
        }

        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        var foreignLeft = await after.BankAccounts.Where(a => a.CompanyId == bankOwner.CompanyId
            && a.CurrencyCode == world.ForeignCurrency).SumAsync(a => a.Balance);
        Assert.Equal(bankCash < 50_000, foreignLeft < foreignCash); // converted only when short
        // The amounts on the depositor's own statement rows.
        var own = await after.LedgerEntries.AsNoTracking().Where(e => e.CompanyId == depositor.CompanyId).ToListAsync();
        Assert.Equal(-50_000m, own.Where(e => e.Category == LedgerCategory.DepositMade).Sum(e => e.Amount));
        Assert.Equal(deposit, own.Where(e => e.Category == LedgerCategory.DepositWithdrawn).Sum(e => e.Amount));
        var rows = await after.LedgerEntries.AsNoTracking()
            .Where(e => e.Category == LedgerCategory.CentralBankBorrow).ToListAsync();
        Assert.Equal(bankCash == 0, rows.Count > 0); // with 20,000 the converted cash covers the rest
        Assert.All(rows, row => Assert.True(row.Amount > 0m, "Central bank funding is money coming in."));

        // The bank's cash flow from banking: the deposit in, the payout out, and what the central bank lent or got back.
        var repaid = await after.LedgerEntries.AsNoTracking()
            .Where(e => e.Category == LedgerCategory.CentralBankRepay).SumAsync(e => e.Amount);
        var ledger = await TestHelpers.ExecuteGraphQlAsync(
            client, "query($id: UUID!) { companyLedger(companyId: $id) { cashFromBanking } }",
            new { id = bankOwner.CompanyId }, bankOwner.Token);
        Assert.Equal(
            50_000m - deposit + rows.Sum(row => row.Amount) + repaid,
            ledger.GetProperty("data").GetProperty("companyLedger").GetProperty("cashFromBanking").GetDecimal());
    }

    [Fact]
    public async Task OnlyTheOwnerOpensABank_AndItsBaseCapitalIsCountedOnce()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 911);
        var (owner, stranger) = (world.Players[0], world.Players[1]);
        var info = await TestHelpers.ExecuteGraphQlAsync(
            client, "query($id: UUID!) { bankInfo(bankBuildingId: $id) { baseCapitalRequirement } }",
            new { id = world.BankBuildingId }, stranger.Token);
        var opening = info.GetProperty("data").GetProperty("bankInfo").GetProperty("baseCapitalRequirement").GetDecimal();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bank = await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId);
            (bank.BaseCapitalDeposited, bank.TotalDeposits) = (false, 0m);
            foreach (var companyId in new[] { owner.CompanyId, stranger.CompanyId })
            {
                (await db.BankAccounts.FirstAsync(a => a.CompanyId == companyId && a.CurrencyCode == world.CityCurrency)).Balance = opening;
            }

            await db.SaveChangesAsync();
        }

        var refused = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: OpenBankAccountInput!) { openBankAccount(input: $input) { id } }",
            new { input = new { bankBuildingId = world.BankBuildingId, depositorCompanyId = stranger.CompanyId, amount = opening } },
            stranger.Token);
        Assert.Contains("BANK_NOT_INITIALIZED", DescribeError(refused));
        Assert.Equal(0m, await TotalDepositsAsync(factory, world.BankBuildingId));

        // A running tick holds this lock while it adds interest to the deposit total, so a deposit has to wait for it.
        Task<System.Text.Json.JsonElement> deposit;
        using (await StockLimitOrderMatchingService.LockOrderBookAsync())
        {
            deposit = TestHelpers.ExecuteGraphQlAsync(
                client, "mutation($id: UUID!) { initiateBaseDeposit(bankBuildingId: $id) { baseCapitalDeposited } }",
                new { id = world.BankBuildingId }, owner.Token);
            Assert.NotSame(deposit, await Task.WhenAny(deposit, Task.Delay(TimeSpan.FromSeconds(1))));
        }

        Assert.Null(DescribeError(await deposit));
        Assert.Equal(opening, await TotalDepositsAsync(factory, world.BankBuildingId));

        // The same goes for a customer's deposit into the now open bank.
        using (await StockLimitOrderMatchingService.LockOrderBookAsync())
        {
            deposit = TestHelpers.ExecuteGraphQlAsync(
                client, "mutation($input: OpenBankAccountInput!) { openBankAccount(input: $input) { id } }",
                new { input = new { bankBuildingId = world.BankBuildingId, depositorCompanyId = stranger.CompanyId, amount = 100m } },
                stranger.Token);
            Assert.NotSame(deposit, await Task.WhenAny(deposit, Task.Delay(TimeSpan.FromSeconds(1))));
        }

        Assert.Null(DescribeError(await deposit));
        Assert.Equal(opening + 100m, await TotalDepositsAsync(factory, world.BankBuildingId));
    }

    private static async Task<decimal> TotalDepositsAsync(ApiWebApplicationFactory factory, Guid bankId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Buildings.Where(b => b.Id == bankId).Select(b => b.TotalDeposits).SingleAsync();
    }

    private sealed record Books(Dictionary<Guid, decimal> Balances, HashSet<Guid> Rows);

    private static async Task<Books> ReadBooksAsync(ApiWebApplicationFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return new Books(
            await db.BankAccounts.AsNoTracking().Where(a => a.CompanyId != null).ToDictionaryAsync(a => a.Id, a => a.Balance),
            (await db.LedgerEntries.AsNoTracking().Select(e => e.Id).ToListAsync()).ToHashSet());
    }

    /// <summary>A bank statement is the balance walked back through its rows, so each account must match its own.</summary>
    private static async Task AssertEachAccountMatchesItsRowsAsync(
        ApiWebApplicationFactory factory, Books books, Guid? onlyAccountId = null)
    {
        var now = await ReadBooksAsync(factory);
        await using var scope = factory.Services.CreateAsyncScope();
        var rows = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().LedgerEntries.AsNoTracking().ToListAsync())
            .Where(e => !books.Rows.Contains(e.Id)).ToList();
        if (onlyAccountId is null)
        {
            Assert.All(rows, row => Assert.True(row.BankAccountId.HasValue, $"{row.Category} is filed under no account."));
        }

        Assert.All(now.Balances.Where(a => onlyAccountId is null || a.Key == onlyAccountId), account => Assert.Equal(
            account.Value - books.Balances.GetValueOrDefault(account.Key),
            rows.Where(row => row.BankAccountId == account.Key).Sum(row => row.Amount)));
    }

    [Fact]
    public async Task GoldSwaps_KeepInvariants()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 910);
        var trader = world.Players[2];
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pool = await db.GoldAmmPools.FirstOrDefaultAsync(p => p.CurrencyCode == "USD");
            if (pool is null)
            {
                db.GoldAmmPools.Add(pool = new GoldAmmPool { Id = Guid.NewGuid(), CurrencyCode = "USD" });
            }

            (pool.FiatReserve, pool.GoldReserve) = (100_000m, 50m);
            await db.SaveChangesAsync();
        }

        EconomySnapshot baseline;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            baseline = await EconomyInvariantChecker.TakeSnapshotAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }

        async Task<(decimal Fiat, decimal Gold, decimal TraderGold)> HoldingsAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pool = await db.GoldAmmPools.AsNoTracking().SingleAsync(p => p.CurrencyCode == "USD");
            var gold = await db.PlayerGoldBalances.AsNoTracking().Where(g => db.Companies.Any(c => c.Id == trader.CompanyId && c.PlayerId == g.PlayerId)).SumAsync(g => g.Balance);
            return (pool.FiatReserve, pool.GoldReserve, gold);
        }

        foreach (var (direction, amount) in new[] { ("FIAT_TO_GOLD", 500m), ("GOLD_TO_FIAT", 0.1m) })
        {
            var before = await HoldingsAsync();
            Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
                client,
                "mutation($input: ExecuteGoldAmmSwapInput!) { executeGoldAmmSwap(input: $input) { tradeId } }",
                new { input = new { direction, currencyCode = "USD", amount, minOutputAmount = 0m } },
                trader.Token)));
            await AssertInvariantsAsync(factory, baseline, 910, 1);
            var after = await HoldingsAsync();
            // Gold only moves between the pool and the trader, in the direction asked for.
            Assert.Equal(before.Gold + before.TraderGold, after.Gold + after.TraderGold);
            var bought = direction == "FIAT_TO_GOLD";
            Assert.Equal(bought, after.TraderGold > before.TraderGold);
            Assert.Equal(bought, after.Fiat > before.Fiat);
        }

        await using var verify = factory.Services.CreateAsyncScope();
        Assert.Equal(2, await verify.ServiceProvider.GetRequiredService<AppDbContext>().GoldAmmTradeRecords.CountAsync());
    }
}
