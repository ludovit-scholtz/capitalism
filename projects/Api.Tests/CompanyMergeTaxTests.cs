using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Api.Data;
using Api.Data.Entities;
using Api.Types;
using Api.Engine;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>
/// Regression tests for merge-time tax settlement in <c>mergeCompany</c>.
/// Verifies that a cash-poor target company cannot escape tax and that the
/// settled tax is clamped to the target's available balance and recorded as paid.
/// </summary>
public sealed class CompanyMergeTaxTests
{
    private const decimal TaxRatePercent = 15m;

    private static async Task<JsonElement> ExecuteGraphQlAsync(
        HttpClient client, string query, object? variables = null, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/graphql")
        {
            Content = new StringContent(JsonSerializer.Serialize(new { query, variables }), Encoding.UTF8, "application/json"),
        };
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<JsonElement>(body);
    }

    private static async Task<string> RegisterAndGetTokenAsync(HttpClient client, string email)
    {
        var result = await ExecuteGraphQlAsync(
            client,
            """
            mutation Register($input: RegisterInput!) {
              register(input: $input) { token }
            }
            """,
            new { input = new { email, displayName = "Merge Tax Test", password = "TestPass123!" } });
        return result.GetProperty("data").GetProperty("register").GetProperty("token").GetString()!;
    }

    private static BankAccount NewBankAccount(Guid companyId, decimal balance, string currency = "USD")
        => new()
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            AccountNumber = (Math.Abs(Guid.NewGuid().GetHashCode()) % 100_000_000L).ToString("D16"),
            CurrencyCode = currency,
            Balance = balance,
            IsGovernmentAccount = false,
            CreatedAtUtc = DateTime.UtcNow,
        };

    /// <summary>
    /// Seeds a player-controlled target (100% owned) with the given balance and taxable
    /// revenue plus an empty destination company, then executes the merge. Returns the
    /// reported cash transferred to the destination and its post-merge bank balance.
    /// </summary>
    private static async Task<(decimal CashTransferred, decimal DestinationBalance)> RunMergeAsync(
        decimal targetBalance, decimal taxableRevenue, decimal targetCrownBalance = 0m, decimal reservedDividend = 0m)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();

        var email = $"merge-tax-{Guid.NewGuid():N}@example.com";
        var token = await RegisterAndGetTokenAsync(client, email);

        Guid targetCompanyId;
        Guid destinationCompanyId;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var playerId = await db.Players.Where(p => p.Email == email).Select(p => p.Id).FirstAsync();

            var gameState = await db.GameStates.FirstOrDefaultAsync();
            if (gameState is null)
            {
                db.GameStates.Add(new GameState { CurrentTick = 0L, TaxRate = TaxRatePercent });
            }
            else
            {
                gameState.TaxRate = TaxRatePercent;
            }

            var destination = new Company
            {
                Id = Guid.NewGuid(),
                PlayerId = playerId,
                Name = "Destination Co",
                Cash = 0m,
                TotalSharesIssued = 100m,
                FoundedAtUtc = DateTime.UtcNow,
                FoundedAtTick = 0L,
            };
            var target = new Company
            {
                Id = Guid.NewGuid(),
                PlayerId = playerId,
                Name = "Target Co",
                Cash = 0m,
                TotalSharesIssued = 100m,
                FoundedAtUtc = DateTime.UtcNow,
                FoundedAtTick = 0L,
            };
            db.Companies.AddRange(destination, target);
            db.BankAccounts.Add(NewBankAccount(destination.Id, 0m));
            var targetAccount = NewBankAccount(target.Id, targetBalance);
            db.BankAccounts.Add(targetAccount);
            if (targetCrownBalance > 0m)
                db.BankAccounts.Add(NewBankAccount(target.Id, targetCrownBalance, "CZK"));

            // Player directly owns 100% of the target so the 90% merge threshold is met.
            db.Shareholdings.Add(new Shareholding
            {
                Id = Guid.NewGuid(),
                CompanyId = target.Id,
                OwnerPlayerId = playerId,
                ShareCount = 100m,
            });

            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                CompanyId = target.Id,
                BankAccountId = targetAccount.Id,
                Category = LedgerCategory.Revenue,
                Description = "Taxable revenue",
                Amount = taxableRevenue,
                RecordedAtTick = 0L,
                RecordedAtUtc = DateTime.UtcNow,
            });

            if (reservedDividend > 0m)
            {
                // A vote still open, its payout already taken off the account.
                db.DividendProposals.Add(new DividendProposal
                {
                    Id = Guid.NewGuid(), CompanyId = target.Id, StockSymbol = "TGT", ProposedByAccountId = playerId,
                    DividendPerShare = reservedDividend / 100m, TotalPayout = reservedDividend,
                    Status = DividendProposalStatus.Voting, ProposedAtTick = 0L, VotingOpenTick = 0L, VotingCloseTick = 100L,
                });
                db.LedgerEntries.Add(new LedgerEntry
                {
                    Id = Guid.NewGuid(), CompanyId = target.Id, BankAccountId = targetAccount.Id, Category = LedgerCategory.Dividend,
                    Description = "Reserved USD dividend payout for shareholder vote.", Amount = -reservedDividend,
                    RecordedAtTick = 0L, RecordedAtUtc = DateTime.UtcNow,
                });
            }

            // Both companies hold shares of a third one, where only the target has voted so far.
            var third = new Company
            {
                Id = Guid.NewGuid(), PlayerId = playerId, Name = "Third Co", TotalSharesIssued = 100m,
                FoundedAtUtc = DateTime.UtcNow, FoundedAtTick = 0L,
            };
            var thirdProposal = new DividendProposal
            {
                Id = Guid.NewGuid(), CompanyId = third.Id, StockSymbol = "THD", ProposedByAccountId = playerId,
                DividendPerShare = 1m, TotalPayout = 100m, Status = DividendProposalStatus.Voting, VotingCloseTick = 100L,
            };
            db.Companies.Add(third);
            db.DividendProposals.Add(thirdProposal);
            db.Shareholdings.AddRange(
                new Shareholding { Id = Guid.NewGuid(), CompanyId = third.Id, OwnerCompanyId = target.Id, ShareCount = 30m },
                new Shareholding { Id = Guid.NewGuid(), CompanyId = third.Id, OwnerCompanyId = destination.Id, ShareCount = 10m });
            db.DividendVotes.Add(new DividendVote
            {
                Id = Guid.NewGuid(), ProposalId = thirdProposal.Id, VoterAccountId = target.Id, VoterAccountType = "COMPANY",
                SharesVoted = 30m, VoteChoice = DividendVoteChoice.For,
            });

            await db.SaveChangesAsync();
            targetCompanyId = target.Id;
            destinationCompanyId = destination.Id;
        }

        var mergeResult = await ExecuteGraphQlAsync(
            client,
            """
            mutation MergeCompany($input: MergeCompanyInput!) {
              mergeCompany(input: $input) {
                destinationCompanyId
                cashTransferred
              }
            }
            """,
            new { input = new { targetCompanyId, destinationCompanyId } },
            token);

        Assert.False(mergeResult.TryGetProperty("errors", out _), mergeResult.ToString());
        var cashTransferred = mergeResult.GetProperty("data").GetProperty("mergeCompany").GetProperty("cashTransferred").GetDecimal();

        await using (var verifyScope = factory.Services.CreateAsyncScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.Companies.AnyAsync(c => c.Id == targetCompanyId));
            // No bank account is left with a negative balance after settlement.
            Assert.False(await db.BankAccounts.AnyAsync(a => a.Balance < 0m));
            // The rows of each moved account add up to its balance, so its statement starts from nothing.
            foreach (var account in await db.BankAccounts.Where(a => a.CompanyId == destinationCompanyId).ToListAsync())
            {
                var rowsTotal = await db.LedgerEntries
                    .Where(e => e.CompanyId == destinationCompanyId && e.BankAccountId == account.Id)
                    .SumAsync(e => e.Amount);
                Assert.Equal(account.Balance, rowsTotal);

                // In statement order the account never shows below zero.
                var running = 0m;
                foreach (var row in await db.LedgerEntries.Where(e => e.BankAccountId == account.Id)
                    .OrderBy(e => e.RecordedAtTick).ThenBy(e => e.RecordedAtUtc).ToListAsync())
                {
                    running += row.Amount;
                    Assert.True(running >= 0m, $"running balance {running}");
                }
            }

            if (targetCrownBalance > 0m)
            {
                var crownsInUsd = targetCrownBalance * await Query.ComputeForexRateAsync(db, "CZK", "USD");
                Assert.InRange(cashTransferred, targetBalance + crownsInUsd - 0.01m, targetBalance + crownsInUsd + 0.01m);
                Assert.True(cashTransferred < targetBalance + targetCrownBalance, "crowns must not count as dollars");
            }

            var passedOn = await db.DividendVotes.SingleAsync();
            Assert.Equal((destinationCompanyId, 40m), (passedOn.VoterAccountId, passedOn.SharesVoted));

            var destinationAccounts = await db.BankAccounts.Where(a => a.CompanyId == destinationCompanyId).ToListAsync();
            var destinationBalance = destinationAccounts.Sum(a => a.Balance);

            // The settlement tax stays on the statement, filed under the successor.
            var taxDue = taxableRevenue * TaxRatePercent / 100m;
            var taxRows = await db.LedgerEntries.Where(e => e.CompanyId == destinationCompanyId && e.Category == LedgerCategory.MergerTax).ToListAsync();
            Assert.Equal(Math.Min(taxDue, targetBalance + reservedDividend + targetCrownBalance), -taxRows.Sum(e => e.Amount), 0);

            if (reservedDividend > 0m)
            {
                Assert.Equal(reservedDividend, await db.LedgerEntries
                    .Where(e => e.CompanyId == destinationCompanyId && e.Category == LedgerCategory.Dividend).SumAsync(e => e.Amount));
                Assert.True(await db.PlayerNotifications.AnyAsync(n => n.Title == "Dividend vote cancelled"));
            }

            // Cash in several currencies is converted to the company's currency (EUR without buildings) before it is added up.
            var ledger = await ExecuteGraphQlAsync(
                client,
                "query Cash($companyId: UUID!) { companyLedger(companyId: $companyId) { currentCash } }",
                new { companyId = destinationCompanyId },
                token);
            var expectedCash = 0m;
            foreach (var account in destinationAccounts)
            {
                expectedCash += account.Balance * await Query.ComputeForexRateAsync(db, account.CurrencyCode, "EUR");
            }

            Assert.InRange(
                ledger.GetProperty("data").GetProperty("companyLedger").GetProperty("currentCash").GetDecimal(),
                expectedCash - 0.01m, expectedCash + 0.01m);
            return (cashTransferred, destinationBalance);
        }
    }

    [Fact]
    public async Task MergeCompany_WithAnOpenDividendVote_ReturnsTheReserveBeforeTax()
    {
        var (cashTransferred, destinationBalance) =
            await RunMergeAsync(targetBalance: 1_000m, taxableRevenue: 10_000m, reservedDividend: 5_000m);

        Assert.Equal(4_500m, cashTransferred);
        Assert.Equal(4_500m, destinationBalance);
    }

    [Fact]
    public async Task MergeCompany_CashPoorTarget_ClampsTaxToAvailableBalanceSoCashCannotEscape()
    {
        // Taxable revenue of 10_000 at 15% owes 1_500 in tax — far more than the $50 balance.
        // The whole balance must be consumed as tax; nothing may carry over to the destination.
        var (cashTransferred, destinationBalance) = await RunMergeAsync(targetBalance: 50m, taxableRevenue: 10_000m);

        Assert.Equal(0m, cashTransferred);
        Assert.Equal(0m, destinationBalance);
    }

    [Fact]
    public async Task MergeCompany_CashRichTarget_SettlesExactTaxAndTransfersRemainder()
    {
        // Taxable revenue of 10_000 at 15% owes exactly 1_500 in tax. With a $5_000 balance the
        // target pays the full 1_500 and the remaining 3_500 transfers to the destination.
        var (cashTransferred, destinationBalance) = await RunMergeAsync(targetBalance: 5_000m, taxableRevenue: 10_000m);

        Assert.Equal(3_500m, cashTransferred);
        Assert.Equal(3_500m, destinationBalance);
    }

    [Fact]
    public async Task MergeCompany_AccountsInSeveralCurrencies_AreRecordedAndTotalledByCurrency()
        => await RunMergeAsync(targetBalance: 100m, taxableRevenue: 0m, targetCrownBalance: 1_000m);
}
