using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

public sealed class BankCurrencyCoverTests
{
    private static readonly Dictionary<string, decimal> Rates = new() { ["EUR"] = 1m, ["CZK"] = 25m, ["USD"] = 1.25m };

    private static BankAccount Account(Guid company, string currency, decimal balance) => new()
    {
        Id = Guid.NewGuid(), CompanyId = company, CurrencyCode = currency, Balance = balance,
        AccountNumber = $"{Random.Shared.NextInt64(1_000_000_000_000_000L, 9_999_999_999_999_999L)}",
    };

    private static AppDbContext NewContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    [Theory]
    [InlineData(2_500, 1_000, 100, 900)] // converts just what is needed
    [InlineData(5_000, 1_000, 200, 800)]
    [InlineData(100_000, 1_000, 1_000, 0)] // all there is, the rest is the central bank's
    public async Task ConvertsWhatIsNeededFromOtherCurrencies(int needed, int euros, int spentEuros, int leftEuros)
    {
        await using var db = NewContext();
        var company = Guid.NewGuid();
        var eur = Account(company, "EUR", euros);
        var czk = Account(company, "CZK", 0m);
        db.BankAccounts.AddRange(eur, czk);
        await db.SaveChangesAsync();

        var target = await BankCurrencyCover.ConvertAsync(db, company, [eur, czk], "CZK", needed, Rates, 1);

        Assert.Same(czk, target);
        Assert.Equal((leftEuros, spentEuros * 25m), (eur.Balance, czk.Balance));
        var rows = db.LedgerEntries.Local.ToList();
        Assert.Equal(-spentEuros, rows.Single(row => row.BankAccountId == eur.Id).Amount);
        Assert.Equal(spentEuros * 25m, rows.Single(row => row.BankAccountId == czk.Id).Amount);
    }

    [Fact]
    public async Task ASmallNeed_ConvertsALot_AndDepositsAreNeverConverted()
    {
        await using var db = NewContext();
        var company = Guid.NewGuid();
        var deposit = Account(company, "EUR", 10_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (Guid.NewGuid(), 1);
        var eur = Account(company, "EUR", 500m);
        var czk = Account(company, "CZK", 0m);
        db.BankAccounts.AddRange(deposit, eur, czk);
        await db.SaveChangesAsync();

        await BankCurrencyCover.ConvertAsync(db, company, [deposit, eur, czk], "CZK", 0.05m, Rates, 1);

        Assert.Equal(10_000m, deposit.Balance);
        Assert.Equal((420m, 2_000m), (eur.Balance, czk.Balance)); // 100 USD = 80 EUR = 2,000 CZK
    }
}
