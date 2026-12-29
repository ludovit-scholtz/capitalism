using Api.Data;
using Api.Data.Entities;
using Api.Engine.Phases;
using Api.Types;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;

namespace Api.Tests;

/// <summary>Interest rounding, transfer eligibility and the deposit repairs.</summary>
public sealed class DepositLeftoverTests
{
    private static AppDbContext CreateDb() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase($"deposit-leftovers-{Guid.NewGuid():N}").Options);

    private static BankAccount Account(Guid companyId, decimal balance, Guid? bankId = null, bool isCapital = false) => new()
    {
        Id = Guid.NewGuid(), CompanyId = companyId, BankBuildingId = bankId, CurrencyCode = "EUR", Balance = balance,
        IsBaseCapitalDeposit = isCapital, DepositedAtTick = bankId is null ? null : 0, AccountNumber = Guid.NewGuid().ToString("N")[..16],
    };

    private static (Company Company, Building Bank) AddBank(AppDbContext db, decimal total)
    {
        var company = new Company { Id = Guid.NewGuid(), PlayerId = Guid.NewGuid(), Name = "Bank Co" };
        var bank = new Building
        {
            Id = Guid.NewGuid(), CompanyId = company.Id, CityId = Guid.NewGuid(), Type = BuildingType.Bank, Name = "Bank",
            BaseCapitalDeposited = true, TotalDeposits = total,
        };
        db.AddRange(company, bank);
        return (company, bank);
    }

    [Theory]
    [InlineData(0.001, 1000, 1.00)] // a tenth of a cent a tick, which rounding each tick would never pay
    [InlineData(0.004, 1000, 4.00)]
    [InlineData(2.50, 100, 250.00)]
    public void CentsForTick_PaysTheRunningTotalInWholeCents(double perTick, int ticks, double expected)
    {
        var paid = Enumerable.Range(5_000, ticks).Select(tick => BankInterestPhase.CentsForTick((decimal)perTick, tick)).ToList();

        Assert.Equal((decimal)expected, paid.Sum());
        Assert.All(paid, amount => Assert.Equal(decimal.Round(amount, 2), amount));
    }

    [Fact]
    public async Task InterestOnceAddedToADeposit_IsReturnedToTheBankOnce()
    {
        await using var db = CreateDb();
        var (company, bank) = AddBank(db, 1_000m);
        var deposit = Account(Guid.NewGuid(), 1_000m, bank.Id);
        var cash = Account(company.Id, 50m);
        db.AddRange(deposit, cash);
        foreach (var amount in new[] { 3m, 4m })
        {
            db.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(), CompanyId = deposit.CompanyId!.Value, BuildingId = bank.Id, BankAccountId = deposit.Id,
                Category = LedgerCategory.DepositInterestReceived, Amount = amount, Description = "Deposit interest",
            });
        }

        await db.SaveChangesAsync();

        await AppDbInitializer.RefundDoublePaidInterestAsync(db);
        await AppDbInitializer.RefundDoublePaidInterestAsync(db);

        Assert.Equal(57m, (await db.BankAccounts.SingleAsync(a => a.Id == cash.Id)).Balance);
        Assert.Equal(1_000m, (await db.BankAccounts.SingleAsync(a => a.Id == deposit.Id)).Balance);
    }

    [Fact]
    public async Task DepositTotals_AreRecountedFromOpenAccounts()
    {
        await using var db = CreateDb();
        var (company, bank) = AddBank(db, 99_000_000m);
        var closed = Account(Guid.NewGuid(), 700m, bank.Id);
        closed.ClosedAtUtc = DateTime.UtcNow;
        db.AddRange(Account(company.Id, 12_000_000m, bank.Id, isCapital: true), Account(Guid.NewGuid(), 500m, bank.Id), closed);
        await db.SaveChangesAsync();

        await AppDbInitializer.RecountBankDepositTotalsAsync(db);

        Assert.Equal(10_000_500m, (await db.Buildings.SingleAsync()).TotalDeposits);
    }

    [Theory]
    [InlineData(6_000_000, 10_000_500, 10_000_500)] // capital spent on withdrawals stays counted
    [InlineData(6_000_000, 500, 6_000_500)] // never counted: at least what is held
    public async Task DepositTotals_KeepAPlausibleCapitalShare(int capital, int before, int after)
    {
        await using var db = CreateDb();
        var (company, bank) = AddBank(db, before);
        db.AddRange(Account(company.Id, capital, bank.Id, isCapital: true), Account(Guid.NewGuid(), 500m, bank.Id));
        await db.SaveChangesAsync();

        await AppDbInitializer.RecountBankDepositTotalsAsync(db);

        Assert.Equal(after, (await db.Buildings.SingleAsync()).TotalDeposits);
    }

    [Theory]
    [InlineData(100, 5, 100, 1, 3)] // half old money, half new
    [InlineData(0, 5, 100, 1, 1)] // an emptied deposit starts at the current rate
    [InlineData(1000000, 5, 1, 0, 5)] // a tiny top-up cannot wipe the rate of what is there
    public void ToppingUpADeposit_WeighsTheRates(int held, int heldRate, int added, int bankRate, int expected)
        => Assert.Equal(expected, Math.Round(Mutation.BlendedRate(held, heldRate, added, bankRate)!.Value, 2));

    [Fact]
    public void TransferRules_MatchWhatTheMutationRefuses()
    {
        var owner = Guid.NewGuid();
        var bank = new Building { Id = Guid.NewGuid(), CompanyId = owner, Type = BuildingType.Bank, Name = "Bank", BaseCapitalDeposited = true };
        var capital = Account(owner, 10_000_000m, bank.Id, isCapital: true);
        var ownDeposit = Account(owner, 5m, bank.Id);
        var customer = Account(Guid.NewGuid(), 5m, bank.Id);

        Assert.False(Mutation.CanReceiveTransfer(capital, bank));
        Assert.False(Mutation.CanReceiveTransfer(ownDeposit, bank));
        Assert.True(Mutation.CanReceiveTransfer(customer, bank));
        Assert.True(Mutation.CanReceiveTransfer(Account(owner, 0m), null));
        Assert.False(Mutation.CanSendTransfer(capital, bank));
        capital.Balance += 1m;
        Assert.True(Mutation.CanSendTransfer(capital, bank));
        bank.BaseCapitalDeposited = false;
        Assert.False(Mutation.CanReceiveTransfer(customer, bank));
        bank.DestroyedAtUtc = DateTime.UtcNow;
        Assert.True(Mutation.CanSendTransfer(capital, bank));
        Assert.True(Mutation.CanSendTransfer(capital, bank, owedByRuin: 5m));
        capital.Balance -= 1m; // exactly the requirement: all of it backs what is owed
        Assert.False(Mutation.CanSendTransfer(capital, bank, owedByRuin: capital.Balance));
    }

    [Fact]
    public void OwnBaseCapital_IsNotCashThatLeftTheCompany()
    {
        var entries = new[]
        {
            new LedgerEntry { Category = LedgerCategory.DepositMade, Amount = -10m, Description = "Base capital deposit to activate Bank" },
            new LedgerEntry { Category = LedgerCategory.DepositWithdrawn, Amount = 2m, Description = "Excess base capital of Bank returned" },
            new LedgerEntry { Category = LedgerCategory.DepositMade, Amount = -7m, Description = "Deposit at another bank" },
        };

        Assert.Equal(-8m, LedgerCalculator.GetOwnBaseCapitalMoves(entries));
    }
}
