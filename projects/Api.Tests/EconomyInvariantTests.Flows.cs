using System.Text.Json;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>Invariant runs for the money flows the random generator does not perform.</summary>
public sealed partial class EconomyInvariantTests
{
    [Fact]
    public async Task FoundingCompanies_KeepInvariants()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var registered = await RunAsync(client, null,
            "mutation($input: RegisterInput!) { register(input: $input) { token } }",
            new { input = new { email = $"founder-{Guid.NewGuid():N}@example.com", displayName = "Founder", password = "TestPass123!" } });
        var token = registered.GetProperty("register").GetProperty("token").GetString()!;
        var playerId = (await RunAsync(client, token, "{ me { id } }")).GetProperty("me").GetProperty("id").GetGuid();

        Guid cityId, productId, factoryLotId, shopLotId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            cityId = (await db.Cities.FirstAsync(c => c.Name == "Bratislava")).Id;
            productId = (await db.ProductTypes.FirstAsync(p => p.Slug == "wooden-chair")).Id;
            await LandService.EnsureMinimumAvailableLotsAsync(db, 0, [cityId]);
            await db.SaveChangesAsync();
            factoryLotId = await FreeLotAsync(db, cityId, BuildingType.Factory);
            shopLotId = await FreeLotAsync(db, cityId, BuildingType.SalesShop);
        }

        // Registered before the snapshot: registration itself fills a wallet.
        var other = await RunAsync(client, null!,
            "mutation($input: RegisterInput!) { register(input: $input) { token } }",
            new { input = new { email = $"granted-{Guid.NewGuid():N}@example.com", displayName = "Granted", password = "TestPass123!" } });
        var baseline = await SnapshotAsync(factory);
        await RunAsync(client, token,
            "mutation($input: StartOnboardingCompanyInput!) { startOnboardingCompany(input: $input) { company { id } } }",
            new { input = new { industry = "FURNITURE", cityId, ipoRaiseTarget = 400000, companyName = "Founded Co", factoryLotId } });
        await RunAsync(client, token,
            "mutation($input: FinishOnboardingInput!) { finishOnboarding(input: $input) { company { id } } }",
            new { input = new { productTypeId = productId, shopLotId } });
        await TickAsync(factory);
        await RunAsync(client, other.GetProperty("register").GetProperty("token").GetString()!,
            "mutation($input: CreateCompanyInput!) { createCompany(input: $input) { id } }",
            new { input = new { name = "Second Co" } });
        await TickAsync(factory);

        // The founder's own money goes into the first company; another player's first one is granted, with a statement row.
        var contribution = new Dictionary<(Guid, string), decimal>
        {
            [(playerId, PersonalBankAccountService.SettlementCurrencyCode)] = -200_000m, // the starter founder contribution
        };
        await AssertNoViolationsAsync(factory, baseline, contribution);
    }

    [Fact]
    public async Task GoldPoolLiquidity_KeepsInvariants()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 912);
        var provider = world.Players[2];
        var playerId = (await RunAsync(client, provider.Token, "{ me { id } }")).GetProperty("me").GetProperty("id").GetGuid();
        Guid poolId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pool = await db.GoldAmmPools.FirstOrDefaultAsync(p => p.CurrencyCode == "USD");
            if (pool is null)
            {
                db.GoldAmmPools.Add(pool = new GoldAmmPool { Id = Guid.NewGuid(), CurrencyCode = "USD" });
            }

            (pool.FiatReserve, pool.GoldReserve, pool.TotalLiquidityShares) = (100_000m, 50m, 1_000m);
            poolId = pool.Id;
            await db.SaveChangesAsync();
        }

        async Task<(decimal Fiat, decimal Gold)> PoolAndProviderAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var pool = await db.GoldAmmPools.AsNoTracking().SingleAsync(p => p.Id == poolId);
            var fiat = await db.BankAccounts.Where(a => a.PlayerId == playerId && a.CompanyId == null && a.CurrencyCode == "USD")
                .SumAsync(a => a.Balance);
            var gold = await db.PlayerGoldBalances.Where(g => g.PlayerId == playerId).SumAsync(g => g.Balance);
            return (pool.FiatReserve + fiat, pool.GoldReserve + gold);
        }

        var baseline = await SnapshotAsync(factory);
        // Gold to provide with: bought from the pool, which leaves a trade record.
        await RunAsync(client, provider.Token,
            "mutation($input: ExecuteGoldAmmSwapInput!) { executeGoldAmmSwap(input: $input) { tradeId } }",
            new { input = new { direction = "FIAT_TO_GOLD", currencyCode = "USD", amount = 2_000m, minOutputAmount = 0m } });
        var held = await PoolAndProviderAsync();
        var added = (await RunAsync(client, provider.Token,
            "mutation($input: AddGoldAmmLiquidityInput!) { addGoldAmmLiquidity(input: $input) { positionId fiatProvided } }",
            new { input = new { poolId, fiatAmount = 1_000m, maxGoldAmount = 0m } })).GetProperty("addGoldAmmLiquidity");
        var afterAdding = await PoolAndProviderAsync();
        await TickAsync(factory);
        Assert.Equal(held, await PoolAndProviderAsync());
        var removed = (await RunAsync(client, provider.Token,
            "mutation($input: RemoveGoldAmmLiquidityInput!) { removeGoldAmmLiquidity(input: $input) { fiatReturned } }",
            new { input = new { positionId = added.GetProperty("positionId").GetGuid(), shareFraction = 1m } }))
            .GetProperty("removeGoldAmmLiquidity");
        Assert.Equal(held, afterAdding);
        Assert.Equal(held, await PoolAndProviderAsync());
        // With no trade in between, the provider gets back what was put in, to within share rounding.
        Assert.Equal(1_000m, removed.GetProperty("fiatReturned").GetDecimal(), 2);

        // Providing and withdrawing liquidity leaves no record of the provider's money, so the run states it.
        await AssertNoViolationsAsync(factory, baseline, new Dictionary<(Guid, string), decimal>
        {
            [(playerId, "USD")] = removed.GetProperty("fiatReturned").GetDecimal() - added.GetProperty("fiatProvided").GetDecimal(),
        });
    }

    [Fact]
    public async Task DepositsAtAGovernmentBank_KeepInvariants()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 913);
        var depositor = world.Players[1];
        Guid bankId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bank = await db.Buildings
                .Where(b => b.Type == BuildingType.Bank && b.IsGovernmentOwned && b.City.CurrencyCode == world.CityCurrency)
                .OrderBy(b => b.Name)
                .FirstAsync();
            bank.DepositInterestRatePercent = 10m;
            bankId = bank.Id;
            await db.SaveChangesAsync();
        }

        var baseline = await SnapshotAsync(factory);
        const string open = "mutation($input: OpenBankAccountInput!) { openBankAccount(input: $input) { id } }";
        const string close = "mutation($input: CloseBankAccountInput!) { closeBankAccount(input: $input) { id } }";
        var depositId = (await RunAsync(client, depositor.Token, open,
            new { input = new { bankBuildingId = bankId, depositorCompanyId = depositor.CompanyId, amount = 50_000m } }))
            .GetProperty("openBankAccount").GetProperty("id").GetGuid();
        for (var tick = 0; tick < 3; tick++)
        {
            await TickAsync(factory);
        }

        decimal balance;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var deposit = await db.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == depositId);
            Assert.True(deposit.TotalInterestPaid > 0m, "No interest was paid.");
            balance = deposit.Balance;
            Assert.Equal(50_000m, balance);
        }

        await AssertNoViolationsAsync(factory, baseline);
        await RunAsync(client, depositor.Token, close, new { input = new { depositId, amount = balance } });
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.NotNull((await db.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == depositId)).ClosedAtUtc);
        }

        await AssertNoViolationsAsync(factory, baseline);
    }

    /// <summary>The government takes over as much of the owner's cash as it now owes depositors, if there is that much.</summary>
    [Theory]
    [InlineData(1_000_000, 0, 50_000)]
    [InlineData(20_000, 0, 20_000)]
    [InlineData(0, 50_000, 50_000)] // all of the cash is reserved by an open buy order
    [InlineData(0, 0, 0)]
    public async Task PurgingABankOwner_KeepsInvariants(int ownerCash, int reserved, int handedOver)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 914);
        var (owner, depositor) = (world.Players[0], world.Players[1]);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var baseCapital = NewAccount(owner.CompanyId, world.CityCurrency, 300_000m);
            (baseCapital.BankBuildingId, baseCapital.IsBaseCapitalDeposit) = (world.BankBuildingId, true);
            db.BankAccounts.Add(baseCapital);
            (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).DepositInterestRatePercent = 10m;
            await db.SaveChangesAsync();
        }

        await RunAsync(client, depositor.Token,
            "mutation($input: OpenBankAccountInput!) { openBankAccount(input: $input) { id } }",
            new { input = new { bankBuildingId = world.BankBuildingId, depositorCompanyId = depositor.CompanyId, amount = 50_000m } });

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cash = await db.BankAccounts
                .Where(a => a.CompanyId == owner.CompanyId && a.BankBuildingId == null)
                .ToListAsync();
            cash.ForEach(account => account.Balance = 0m);
            var paying = cash.First(account => account.CurrencyCode == world.CityCurrency);
            paying.Balance = ownerCash;
            if (reserved > 0)
            {
                db.LimitOrders.Add(new LimitOrder
                {
                    Id = Guid.NewGuid(), CompanyId = depositor.CompanyId, OwnerCompanyId = owner.CompanyId,
                    Quantity = 1, LimitPrice = reserved, SettlementBankAccountId = paying.Id, ReservedCashRemaining = reserved,
                });
            }

            await db.SaveChangesAsync();
        }

        var baseline = await SnapshotAsync(factory);
        Guid governmentId;
        var unrecordedCompany = new Dictionary<Guid, decimal>();
        var unrecordedPersonal = new Dictionary<(Guid, string), decimal>();
        List<Guid> purgedAccounts;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var player = await db.Players.SingleAsync(p => db.Companies.Any(c => c.Id == owner.CompanyId && c.PlayerId == p.Id));
            var personal = await db.BankAccounts.AsNoTracking()
                .Where(a => a.PlayerId == player.Id && a.CompanyId == null)
                .ToListAsync();
            purgedAccounts = personal.Select(a => a.Id).ToList();
            foreach (var account in personal)
            {
                unrecordedPersonal[(player.Id, account.CurrencyCode)] = -account.Balance;
            }

            // The company disappears with its statement; the government takes over the bank and its base capital.
            governmentId = (await db.Companies.SingleAsync(c => c.Player.Email == GovernmentActorConstants.GovernmentEmail)).Id;
            unrecordedCompany[owner.CompanyId] = -baseline.CompanyBalances[owner.CompanyId];
            unrecordedCompany[governmentId] = 300_000m;
            // PostgreSQL deletes a removed company's statement rows by cascade; the in-memory database only does
            // that for rows it has loaded.
            await db.LedgerEntries.Where(e => e.CompanyId == owner.CompanyId).LoadAsync();
            await new PlayerAccountPurgeService(db).PurgeAsync(player.Email, CancellationToken.None);
        }

        await TickAsync(factory);

        await using var verify = factory.Services.CreateAsyncScope();
        var takenOver = await verify.ServiceProvider.GetRequiredService<AppDbContext>().LedgerEntries.AsNoTracking()
            .Where(e => e.CompanyId == governmentId && e.BuildingId == world.BankBuildingId
                && e.Category == LedgerCategory.BankAccountTransferIn)
            .SumAsync(e => e.Amount);
        Assert.Equal(handedOver, takenOver);
        var violations = await EconomyInvariantChecker.CheckAllAsync(
            verify.ServiceProvider.GetRequiredService<AppDbContext>(), baseline, unrecordedPersonal, unrecordedCompany);
        // Only the purged player's own accounts may be gone.
        Assert.Equal(
            purgedAccounts.Select(id => $"PERSONAL_ACCOUNT_REMOVED account={id}").Order(),
            violations.Order());
    }

    /// <summary>Runs an operation that has to succeed and returns its <c>data</c>.</summary>
    private static async Task<JsonElement> RunAsync(HttpClient client, string? token, string query, object? variables = null)
    {
        var result = await TestHelpers.ExecuteGraphQlAsync(client, query, variables, token);
        Assert.Null(DescribeError(result));
        return result.GetProperty("data");
    }

    private static Task<Guid> FreeLotAsync(AppDbContext db, Guid cityId, string buildingType)
        => db.BuildingLots
            .Where(l => l.CityId == cityId && l.BuildingId == null && l.OwnerCompanyId == null && l.SuitableTypes.Contains(buildingType))
            .OrderBy(l => l.Price)
            .Select(l => l.Id)
            .FirstAsync();

    private static async Task<EconomySnapshot> SnapshotAsync(ApiWebApplicationFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await EconomyInvariantChecker.TakeSnapshotAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static async Task AssertNoViolationsAsync(
        ApiWebApplicationFactory factory, EconomySnapshot baseline, Dictionary<(Guid, string), decimal>? personal = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var violations = await EconomyInvariantChecker.CheckAllAsync(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(), baseline, personal);
        Assert.True(violations.Count == 0, string.Join('\n', violations));
    }
}
