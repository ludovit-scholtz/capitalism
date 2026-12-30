using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed class WalletLedgerTests
{
    [Fact]
    public async Task EveryPersonalBalanceChange_IsRecorded_AndTheStatementAddsUp()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var (token, playerId) = await RegisterAsync(client);
        Guid walletId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var player = await db.Players.SingleAsync(p => p.Id == playerId);
            var wallet = await db.BankAccounts.SingleAsync(a => a.PlayerId == playerId && a.CurrencyCode == "USD");
            walletId = wallet.Id;

            // A described movement and an undescribed one in the same save.
            await PersonalBankAccountService.DebitTrackedGrossCashAsync(db, player, 100m, movement: WalletMovement.Tax);
            wallet.Balance += 30m;
            await db.SaveChangesAsync();

            // Movements that cancel each other out are still shown.
            await PersonalBankAccountService.DebitTrackedGrossCashAsync(db, player, 5m, movement: WalletMovement.Tax);
            await PersonalBankAccountService.CreditTrackedGrossCashAsync(db, player, 5m, movement: WalletMovement.Dividend("Acme"));
            await db.SaveChangesAsync();

            var rows = await db.WalletEntries.AsNoTracking().Where(e => e.BankAccountId == walletId).ToListAsync();
            Assert.Equal(wallet.Balance, rows.Sum(e => e.Amount));
            Assert.Single(rows, e => e.IsOpening);
        }

        var statement = await StatementAsync(client, token, walletId);

        Assert.Equal(
            [LedgerCategory.BankAccountTransferIn, LedgerCategory.Other, LedgerCategory.Tax, LedgerCategory.Tax, LedgerCategory.Dividend],
            statement.Select(row => row.Category).ToArray());
        Assert.Equal(statement.Sum(row => row.Amount), statement[^1].RunningBalance);
    }

    [Fact]
    public async Task HistoryFromBeforeRowsWereRecorded_StaysAndNothingAppearsTwice()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var (token, playerId) = await RegisterAsync(client);
        Guid walletId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var player = await db.Players.SingleAsync(p => p.Id == playerId);
            walletId = (await db.BankAccounts.SingleAsync(a => a.PlayerId == playerId && a.CurrencyCode == "USD")).Id;
            // As an account from before: no rows, only the dividend record.
            db.WalletEntries.RemoveRange(db.WalletEntries);
            db.DividendPayments.Add(new DividendPayment
            {
                Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), RecipientPlayerId = playerId, TotalAmount = 7m, RecordedAtTick = 1,
            });
            await db.SaveChangesAsync();

            (await db.GameStates.SingleAsync()).CurrentTick = 10;
            await PersonalBankAccountService.CreditTrackedGrossCashAsync(db, player, 9m, movement: WalletMovement.Dividend("Acme"));
            db.DividendPayments.Add(new DividendPayment
            {
                Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), RecipientPlayerId = playerId, TotalAmount = 9m, RecordedAtTick = 10,
            });
            await db.SaveChangesAsync();
        }

        var amounts = (await StatementAsync(client, token, walletId)).Select(row => row.Amount).ToArray();

        Assert.Equal([200_000m, 7m, 9m], amounts);
    }

    private static async Task<(string Token, Guid PlayerId)> RegisterAsync(HttpClient client)
    {
        var response = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"{Guid.NewGuid():N}@example.com", displayName = "Saver", password = "Passw0rd!123" } });
        var result = response.GetProperty("data").GetProperty("register");
        return (result.GetProperty("token").GetString()!, result.GetProperty("player").GetProperty("id").GetGuid());
    }

    /// <returns>The statement's rows, oldest first.</returns>
    private static async Task<List<(string Category, decimal Amount, decimal RunningBalance)>> StatementAsync(
        HttpClient client, string token, Guid accountId)
    {
        var response = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "query($a: UUID) { bankStatement(accountId: $a) { rows { category amount runningBalance } } }",
            new { a = accountId },
            token);
        return response.GetProperty("data").GetProperty("bankStatement").GetProperty("rows").EnumerateArray()
            .Select(row => (row.GetProperty("category").GetString()!, row.GetProperty("amount").GetDecimal(),
                row.GetProperty("runningBalance").GetDecimal()))
            .Reverse()
            .ToList();
    }
}
