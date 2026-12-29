using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// A company earning in one currency and holding two pays income tax at the exchange rate, each account its part in its
    /// own currency with its own statement row.
    /// </summary>
    [Fact]
    public async Task IncomeTax_IsConvertedAndFiledPerAccount()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 957);
        var company = world.Players[1].CompanyId;
        var boundary = (long)GameConstants.TicksPerYear;
        var (eur, czk) = await HoldAsync(factory, company, 5_000m, 300_000m);
        decimal taxUsd;
        Dictionary<string, decimal> rates;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var state = await db.GameStates.SingleAsync();
            state.CurrentTick = boundary - 1;
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(), CompanyId = company, BankAccountId = czk, Category = LedgerCategory.Revenue,
                Description = "Sales", Amount = 2_520_000m, RecordedAtTick = boundary - 1, RecordedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
            rates = await CompanyMoney.LoadRatesAsync(db);
            taxUsd = GameTime.ComputeEstimatedIncomeTax(CompanyMoney.ToUsd(2_520_000m, "CZK", rates), state.TaxRate);
        }

        await TickAsync(factory);

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await verify.LedgerEntries.AsNoTracking()
            .Where(e => e.CompanyId == company && e.Category == LedgerCategory.Tax).ToListAsync();
        Assert.Equal(2, rows.Count);
        var fromCzk = -rows.Single(e => e.BankAccountId == czk).Amount;
        Assert.Equal(0m, (await verify.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == czk)).Balance); // drained first, as the larger
        var fromEur = -rows.Single(e => e.BankAccountId == eur).Amount;
        var paidUsd = CompanyMoney.ToUsd(fromCzk, "CZK", rates) + CompanyMoney.ToUsd(fromEur, "EUR", rates);
        Assert.InRange(paidUsd, taxUsd - 0.01m, taxUsd + 0.01m);
        Assert.Equal(5_000m - fromEur, (await verify.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == eur)).Balance);
    }

    /// <summary>A voted dividend reserves at the exchange rate and, rejected, returns to every account what it gave.</summary>
    [Fact]
    public async Task ARejectedDividend_ReturnsEachAccountItsOwnCurrency()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 958);
        var player = world.Players[1];
        var (eur, czk) = await HoldAsync(factory, player.CompanyId, 900_000m, 3_000_000m);
        decimal shares;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            shares = (await db.Companies.SingleAsync(c => c.Id == player.CompanyId)).TotalSharesIssued;
        }

        await RunAsync(client, player.Token,
            "mutation($input: ProposeDividendInput!) { proposeDividend(input: $input) { id } }",
            new { input = new { stockSymbol = StockSymbolCodec.FromCompanyId(player.CompanyId), dividendPerShare = 1_000_000m / shares } });

        var reserved = await BalancesAsync(factory, eur, czk);
        Assert.Equal(0m, reserved.Eur); // 900,000 EUR is not yet 1,000,000 USD, so the koruna account makes up the rest
        Assert.InRange(reserved.Czk, 1m, 2_999_999m);
        // The paying company's statement for an account shows what the vote took from it (#766).
        var statement = await TestHelpers.ExecuteGraphQlAsync(
            client, "query($c: UUID, $a: UUID) { bankStatement(companyId: $c, accountId: $a) { rows { category amount } } }",
            new { c = player.CompanyId, a = czk }, player.Token);
        var row = Assert.Single(statement.GetProperty("data").GetProperty("bankStatement").GetProperty("rows").EnumerateArray(),
            r => r.GetProperty("category").GetString() == LedgerCategory.Dividend);
        Assert.Equal(reserved.Czk - 3_000_000m, row.GetProperty("amount").GetDecimal());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var proposal = await db.DividendProposals.SingleAsync(p => p.CompanyId == player.CompanyId);
            (await db.GameStates.SingleAsync()).CurrentTick = proposal.VotingCloseTick;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var rows = await verifyScope.ServiceProvider.GetRequiredService<AppDbContext>().LedgerEntries.AsNoTracking()
            .Where(e => e.CompanyId == player.CompanyId && e.Category == LedgerCategory.Dividend).ToListAsync();
        Assert.Equal(4, rows.Count);
        Assert.All(new[] { eur, czk }, account => Assert.Equal(0m, rows.Where(e => e.BankAccountId == account).Sum(e => e.Amount)));
        Assert.Equal(900_000m, (await BalancesAsync(factory, eur, czk)).Eur);
    }

    /// <summary>What a reserve took from an account closed during the vote comes back to an open one, converted.</summary>
    [Fact]
    public async Task ARejectedDividend_ReturnsWhatAClosedAccountGave()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 959);
        var player = world.Players[1];
        var (eur, czk) = await HoldAsync(factory, player.CompanyId, 900_000m, 3_000_000m);
        decimal shares;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            shares = (await db.Companies.SingleAsync(c => c.Id == player.CompanyId)).TotalSharesIssued;
        }

        await RunAsync(client, player.Token,
            "mutation($input: ProposeDividendInput!) { proposeDividend(input: $input) { id } }",
            new { input = new { stockSymbol = StockSymbolCodec.FromCompanyId(player.CompanyId), dividendPerShare = 1_000_000m / shares } });

        var before = await BalancesAsync(factory, eur, czk);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.BankAccounts.SingleAsync(a => a.Id == eur)).ClosedAtUtc = DateTime.UtcNow;
            var proposal = await db.DividendProposals.SingleAsync(p => p.CompanyId == player.CompanyId);
            (await db.GameStates.SingleAsync()).CurrentTick = proposal.VotingCloseTick;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rates = await CompanyMoney.LoadRatesAsync(verify);
        var released = await verify.LedgerEntries.AsNoTracking()
            .Where(e => e.CompanyId == player.CompanyId && e.Category == LedgerCategory.Dividend && e.Amount > 0m)
            .ToListAsync();
        Assert.All(released, row => Assert.Equal(czk, row.BankAccountId));
        var fromEur = CompanyMoney.FromUsd(CompanyMoney.ToUsd(900_000m, "EUR", rates), "CZK", rates);
        var fromCzk = 3_000_000m - before.Czk; // a little of it may be the tick's running costs
        Assert.InRange(released.Sum(row => row.Amount), fromEur, fromEur + fromCzk + 0.01m);
    }

    /// <summary>A vote opened before reserves were converted gives back the plain figure it took.</summary>
    [Fact]
    public async Task ARejectedOlderVote_ReturnsThePlainFigure()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 961);
        var company = world.Players[1].CompanyId;
        var (eur, czk) = await HoldAsync(factory, company, 100m, 5_000_000m);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tick = (await db.GameStates.SingleAsync()).CurrentTick;
            db.DividendProposals.Add(new DividendProposal
            {
                Id = Guid.NewGuid(), CompanyId = company, StockSymbol = StockSymbolCodec.FromCompanyId(company),
                DividendPerShare = 1m, TotalPayout = 1_000_000m, Status = DividendProposalStatus.Voting,
                ProposedAtTick = tick, VotingOpenTick = tick, VotingCloseTick = tick,
            });
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(), CompanyId = company, BankAccountId = eur, Category = LedgerCategory.Dividend,
                Description = "Reserved dividend payout proposal (1 per share) for shareholder vote.",
                Amount = -1_000_000m, RecordedAtTick = tick, RecordedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var released = await verifyScope.ServiceProvider.GetRequiredService<AppDbContext>().LedgerEntries.AsNoTracking()
            .SingleAsync(e => e.CompanyId == company && e.Category == LedgerCategory.Dividend && e.Amount > 0m);
        Assert.Equal(1_000_000m, released.Amount); // not converted
    }

    /// <summary>The ledger history converts each year's figures, grouped by the currency of the account.</summary>
    [Fact]
    public async Task LedgerHistory_ConvertsEveryYearByCurrency()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 960);
        var player = world.Players[1];
        var (eur, czk) = await HoldAsync(factory, player.CompanyId, 0m, 0m);
        Dictionary<string, decimal> rates;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.GameStates.SingleAsync()).CurrentTick = GameConstants.TicksPerYear + 5;
            foreach (var (account, amount) in new[] { (eur, 1_000m), (czk, 25_000m) })
            {
                db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(), CompanyId = player.CompanyId, BankAccountId = account, Category = LedgerCategory.Revenue,
                    Description = "Sales", Amount = amount, RecordedAtTick = 10, RecordedAtUtc = DateTime.UtcNow,
                });
            }

            await db.SaveChangesAsync();
            rates = await CompanyMoney.LoadRatesAsync(db);
        }

        var ledger = await RunAsync(client, player.Token,
            "query($id: UUID!) { companyLedger(companyId: $id) { primaryCurrencyCode history { gameYear totalRevenue taxableIncome } } }",
            new { id = player.CompanyId });

        var summary = ledger.GetProperty("companyLedger");
        var shownIn = summary.GetProperty("primaryCurrencyCode").GetString()!;
        var expected = CompanyMoney.FromUsd(CompanyMoney.ToUsd(1_000m, "EUR", rates), shownIn, rates)
            + CompanyMoney.FromUsd(CompanyMoney.ToUsd(25_000m, "CZK", rates), shownIn, rates);
        var past = summary.GetProperty("history").EnumerateArray()
            .Single(year => year.GetProperty("totalRevenue").GetDecimal() > 0m);
        Assert.InRange(past.GetProperty("totalRevenue").GetDecimal(), expected - 0.02m, expected + 0.02m);
        Assert.InRange(past.GetProperty("taxableIncome").GetDecimal(), expected - 0.02m, expected + 0.02m);
    }

    /// <summary>Leaves the company with just a EUR and a CZK account.</summary>
    private static async Task<(Guid Eur, Guid Czk)> HoldAsync(
        ApiWebApplicationFactory factory, Guid companyId, decimal eurBalance, decimal czkBalance)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.BankAccounts.RemoveRange(await db.BankAccounts.Where(a => a.CompanyId == companyId).ToListAsync());
        var eur = NewAccount(companyId, "EUR", eurBalance);
        var czk = NewAccount(companyId, "CZK", czkBalance);
        db.BankAccounts.AddRange(eur, czk);
        await db.SaveChangesAsync();
        return (eur.Id, czk.Id);
    }

    private static async Task<(decimal Eur, decimal Czk)> BalancesAsync(ApiWebApplicationFactory factory, Guid eur, Guid czk)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return ((await db.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == eur)).Balance,
            (await db.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == czk)).Balance);
    }
}
