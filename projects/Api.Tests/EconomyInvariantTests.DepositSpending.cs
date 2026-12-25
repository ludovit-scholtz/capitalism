using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>Money in a bank deposit leaves it by withdrawal, not by being spent or swapped as ordinary cash.</summary>
    [Fact]
    public async Task ADeposit_IsNotOfferedSwappedOrAssignedToABuilding()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 915);
        var owner = world.Players[1];
        var deposit = NewAccount(owner.CompanyId, world.CityCurrency, 9_000_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (world.BankBuildingId, 0);
        var closed = NewAccount(owner.CompanyId, world.CityCurrency, 0m);
        closed.ClosedAtUtc = DateTime.UtcNow;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.AddRange(deposit, closed);
            // Funded, so that the swap into the deposit is refused for the deposit and not for want of money.
            (await db.BankAccounts.SingleAsync(a => a.Id == owner.AccountC)).Balance = 1_000m;
            await db.SaveChangesAsync();
        }

        var offered = (await RunAsync(client, owner.Token,
            "query($id: UUID!) { companyBankAccounts(companyId: $id) { id } }", new { id = owner.CompanyId }))
            .GetProperty("companyBankAccounts").EnumerateArray().Select(a => a.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(owner.AccountA, offered);
        Assert.DoesNotContain(deposit.Id, offered);

        foreach (var (accountId, code) in new[] { (deposit.Id, "DEPOSIT_ACCOUNT"), (closed.Id, "ACCOUNT_CLOSED") })
        {
            var assigned = await TestHelpers.ExecuteGraphQlAsync(
                client,
                "mutation($input: AssignBuildingBankAccountInput!) { assignBuildingBankAccount(input: $input) { __typename } }",
                new { input = new { buildingId = owner.Buildings[0], bankAccountId = accountId } },
                owner.Token);
            Assert.Contains(code, DescribeError(assigned));
        }

        foreach (var (from, fromCurrency, to, toCurrency) in new[]
                 {
                     (deposit.Id, world.CityCurrency, owner.AccountC, world.ForeignCurrency),
                     (owner.AccountC, world.ForeignCurrency, deposit.Id, world.CityCurrency),
                 })
        {
            var swapped = await TestHelpers.ExecuteGraphQlAsync(
                client,
                "mutation($input: ExecuteForexSwapInput!) { executeForexSwap(input: $input) { __typename } }",
                new { input = new { fromCurrencyCode = fromCurrency, toCurrencyCode = toCurrency, amount = 100m, fromBankAccountId = from, toBankAccountId = to } },
                owner.Token);
            Assert.Contains("DEPOSIT_TRANSFER_NOT_SUPPORTED", DescribeError(swapped));
        }

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(9_000_000m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == deposit.Id)).Balance);
    }

    /// <summary>The largest balance is the deposit, but purchases are charged to the ordinary account.</summary>
    [Fact]
    public async Task TheAccountPickedForAPurchase_IsNeverADeposit()
    {
        await using var factory = new ApiWebApplicationFactory();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var companyId = Guid.NewGuid();
        var ordinary = NewAccount(companyId, "EUR", 10m);
        var deposit = NewAccount(companyId, "EUR", 500m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (Guid.NewGuid(), 0);
        var baseCapital = NewAccount(companyId, "EUR", 900m);
        (baseCapital.BankBuildingId, baseCapital.IsBaseCapitalDeposit) = (Guid.NewGuid(), true);
        db.BankAccounts.AddRange(ordinary, deposit, baseCapital);
        await db.SaveChangesAsync();

        var picked = await Api.Utilities.CompanyBankingService.FindPreferredAccountAsync(db, companyId, "EUR");

        Assert.Equal(ordinary.Id, picked?.Id);
    }
}
