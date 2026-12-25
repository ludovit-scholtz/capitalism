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
    /// Crosses a game-year boundary with taxable company income, a dividend-paying company with a personal shareholder and a
    /// personal share-sale tax reserve: company tax, dividends and personal tax must all be accounted for.
    /// </summary>
    [Fact]
    public async Task GameYearBoundary_SettlesTaxAndDividendsAndKeepsInvariants()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 505);
        var boundary = (long)GameConstants.TicksPerYear;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.GameStates.SingleAsync()).CurrentTick = boundary - 3;
            var seeded = world.Players.Select(p => p.CompanyId).ToList();
            foreach (var company in await db.Companies.Where(c => seeded.Contains(c.Id)).ToListAsync())
            {
                company.DividendPayoutRatio = 0.5m;
                // Sales revenue earned earlier in the year, on the statement and in the account, so there is income to tax.
                var accountId = world.Players.Single(p => p.CompanyId == company.Id).AccountA;
                var account = await db.BankAccounts.SingleAsync(a => a.Id == accountId);
                account.Balance += 50_000m;
                db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(), CompanyId = company.Id, BankAccountId = account.Id, Category = LedgerCategory.Revenue,
                    Description = "Sales", Amount = 50_000m, RecordedAtTick = boundary - 3, RecordedAtUtc = DateTime.UtcNow,
                });
            }

            await db.SaveChangesAsync();
        }

        EconomySnapshot baseline;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            baseline = await EconomyInvariantChecker.TakeSnapshotAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
        }

        // Each player buys into the next company and sells a part, which reserves personal tax and keeps a shareholding.
        for (var i = 0; i < world.Players.Count; i++)
        {
            var issuer = world.Players[(i + 1) % world.Players.Count].CompanyId;
            foreach (var (mutation, type, shares) in new[] { ("buyShares", "BuySharesInput", 100m), ("sellShares", "SellSharesInput", 40m) })
            {
                Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
                    client,
                    $"mutation($input: {type}!) {{ {mutation}(input: $input) {{ __typename }} }}",
                    new { input = new { companyId = issuer, shareCount = shares, tradeAccountType = "PERSON" } },
                    world.Players[i].Token)));
            }
        }

        // A company shareholder too, so dividends also reach a company account.
        var holder = world.Players[0];
        Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: BuySharesInput!) { buyShares(input: $input) { __typename } }",
            new
            {
                input = new
                {
                    companyId = world.Players[2].CompanyId, shareCount = 10m, tradeAccountType = "COMPANY",
                    tradeAccountCompanyId = holder.CompanyId, bankAccountId = holder.AccountUsd,
                },
            },
            holder.Token)));

        // What each player is about to pay, worked out from their sales and not from the code under test.
        var personalTax = new Dictionary<(Guid, string), decimal>();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var sales = await db.PersonTradeRecords.AsNoTracking().Where(t => t.Direction == TradeDirection.Sell).ToListAsync();
            foreach (var sale in sales)
            {
                var key = (sale.PlayerId, PersonalBankAccountService.SettlementCurrencyCode);
                personalTax[key] = personalTax.GetValueOrDefault(key)
                    - decimal.Round(sale.TotalValue * GameConstants.PersonalStockSaleTaxRate, 4, MidpointRounding.AwayFromZero);
            }
        }

        Assert.Equal(world.Players.Count, personalTax.Count);
        Assert.All(personalTax.Values, tax => Assert.True(tax < 0m));

        for (var tick = 0; tick < 4; tick++)
        {
            await TickAsync(factory);
        }

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True((await verify.GameStates.AsNoTracking().SingleAsync()).CurrentTick > boundary);
        var taxRows = await verify.LedgerEntries.AsNoTracking().Where(e => e.Category == LedgerCategory.Tax).ToListAsync();
        Assert.All(world.Players, p => Assert.Contains(taxRows, e => e.CompanyId == p.CompanyId && e.Amount < 0m));
        var dividends = await verify.DividendPayments.AsNoTracking().ToListAsync();
        Assert.Equal(world.Players.Count, dividends.Where(d => d.RecipientPlayerId != null).Select(d => d.RecipientPlayerId).Distinct().Count());
        Assert.Contains(dividends, d => d.RecipientCompanyId == holder.CompanyId);
        Assert.False(await verify.Players.AnyAsync(p => p.PersonalTaxReserve > 0m));
        var violations = await EconomyInvariantChecker.CheckAllAsync(verify, baseline, personalTax);
        Assert.True(violations.Count == 0, $"Invariants violated across the year boundary:\n{string.Join('\n', violations)}");
    }
}
