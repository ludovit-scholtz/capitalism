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

        // What each player is about to pay: their reserve, as far as their wallet covers it.
        var personalTax = new Dictionary<(Guid, string), decimal>();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var reserved = await db.Players.AsNoTracking().Where(p => p.PersonalTaxReserve > 0m).ToListAsync();
            var cash = await PersonalBankAccountService.GetSettlementBalancesByPlayerIdAsync(db, reserved.Select(p => p.Id));
            foreach (var player in reserved)
            {
                personalTax[(player.Id, PersonalBankAccountService.SettlementCurrencyCode)] =
                    -Math.Min(PersonalBankAccountService.GetGrossCash(player, cash), player.PersonalTaxReserve);
            }
        }

        Assert.Equal(world.Players.Count, personalTax.Count);

        for (var tick = 0; tick < 4; tick++)
        {
            await TickAsync(factory);
        }

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var verify = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True((await verify.GameStates.AsNoTracking().SingleAsync()).CurrentTick > boundary);
        Assert.Contains(await verify.LedgerEntries.AsNoTracking().ToListAsync(), e => e.Category == LedgerCategory.Tax);
        Assert.Contains(await verify.DividendPayments.AsNoTracking().ToListAsync(), d => d.RecipientPlayerId != null);
        Assert.False(await verify.Players.AnyAsync(p => p.PersonalTaxReserve > 0m));
        var violations = await EconomyInvariantChecker.CheckAllAsync(verify, baseline, personalTax);
        Assert.True(violations.Count == 0, $"Invariants violated across the year boundary:\n{string.Join('\n', violations)}");
    }
}
