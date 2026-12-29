using System.Text.Json;
using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    private const string TransferMutation = "mutation($input: TransferFundsInput!) { transferFunds(input: $input) { amount } }";

    /// <summary>A transfer into or out of a customer deposit moves the bank's cash and deposit total with it.</summary>
    [Theory]
    [InlineData(1_000_000)]
    [InlineData(0)]
    public async Task TransfersIntoAndOutOfADeposit_KeepInvariants(int bankCashBeforeTransferOut)
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 916);
        var (bankOwner, depositor) = (world.Players[0], world.Players[1]);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).BaseCapitalDeposited = true;
            await db.SaveChangesAsync();
        }

        var opened = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: OpenBankAccountInput!) { openBankAccount(input: $input) { id } }",
            new { input = new { bankBuildingId = world.BankBuildingId, depositorCompanyId = depositor.CompanyId, amount = 50_000m } },
            depositor.Token);
        var depositId = opened.GetProperty("data").GetProperty("openBankAccount").GetProperty("id").GetGuid();
        var baseline = await SnapshotAsync(factory);
        var books = await ReadBooksAsync(factory);
        var totalBefore = await TotalDepositsAsync(factory, world.BankBuildingId);

        async Task<decimal> BankCashAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AppDbContext>().BankAccounts
                .Where(a => a.CompanyId == bankOwner.CompanyId && a.CurrencyCode == world.CityCurrency && a.BankBuildingId == null)
                .SumAsync(a => a.Balance);
        }

        async Task TransferAsync(Guid from, Guid to, decimal amount)
            => Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
                client, TransferMutation, new { input = new { fromBankAccountId = from, toBankAccountId = to, amount } }, depositor.Token)));

        var cash = await BankCashAsync();
        await TransferAsync(depositor.AccountA, depositId, 10_000m);
        Assert.Equal(totalBefore + 10_000m, await TotalDepositsAsync(factory, world.BankBuildingId));
        Assert.Equal(cash + 10_000m, await BankCashAsync());
        await AssertInvariantsAsync(factory, baseline, 916, 1);
        await AssertEachAccountMatchesItsRowsAsync(factory, books);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var owned = await db.BankAccounts
                .Where(a => a.CompanyId == bankOwner.CompanyId && a.BankBuildingId == null)
                .ToListAsync();
            owned.ForEach(account => account.Balance = 0m); // other currencies too, or they would be converted
            owned.First(account => account.CurrencyCode == world.CityCurrency).Balance = bankCashBeforeTransferOut;
            // The bank company's own deposit elsewhere is not cash it can pay with.
            var elsewhere = NewAccount(bankOwner.CompanyId, world.CityCurrency, 100_000m);
            (elsewhere.BankBuildingId, elsewhere.DepositedAtTick) = (Guid.NewGuid(), 0);
            db.BankAccounts.Add(elsewhere);
            var capitalElsewhere = NewAccount(bankOwner.CompanyId, world.CityCurrency, 50_000m);
            (capitalElsewhere.BankBuildingId, capitalElsewhere.IsBaseCapitalDeposit) = (Guid.NewGuid(), true);
            db.BankAccounts.Add(capitalElsewhere);
            await db.SaveChangesAsync();
        }

        baseline = await SnapshotAsync(factory);
        books = await ReadBooksAsync(factory);
        await TransferAsync(depositId, depositor.AccountA, 25_000m);
        Assert.Equal(totalBefore - 15_000m, await TotalDepositsAsync(factory, world.BankBuildingId));
        Assert.Equal(Math.Max(0m, bankCashBeforeTransferOut - 25_000m), await BankCashAsync());
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bank = await db.Buildings.AsNoTracking().SingleAsync(b => b.Id == world.BankBuildingId);
            Assert.Equal(bankCashBeforeTransferOut == 0 ? 25_000m : 0m, bank.CentralBankDebt);
            Assert.Equal(100_000m, (await db.BankAccounts.AsNoTracking()
                .SingleAsync(a => a.CompanyId == bankOwner.CompanyId && a.DepositedAtTick != null)).Balance);
        }

        await AssertInvariantsAsync(factory, baseline, 916, 2);
        await AssertEachAccountMatchesItsRowsAsync(factory, books);

        // Two transfers that the deposit can only cover once: one wins, the bank pays once.
        var competing = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => TestHelpers.ExecuteGraphQlAsync(
            client, TransferMutation,
            new { input = new { fromBankAccountId = depositId, toBankAccountId = depositor.AccountA, amount = 30_000m } }, depositor.Token)));
        Assert.Single(competing, result => DescribeError(result) is null);
        Assert.Equal(totalBefore - 45_000m, await TotalDepositsAsync(factory, world.BankBuildingId));
        await AssertInvariantsAsync(factory, baseline, 916, 3);

        // A demolished bank takes no more money.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).DestroyedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        var toClosedBank = await TestHelpers.ExecuteGraphQlAsync(
            client, TransferMutation,
            new { input = new { fromBankAccountId = depositor.AccountA, toBankAccountId = depositId, amount = 10m } }, depositor.Token);
        Assert.Contains("DEPOSIT_TRANSFER_NOT_SUPPORTED", DescribeError(toClosedBank));
    }

    [Fact]
    public async Task BaseCapital_CannotBeTransferredOut_ButMoneyAboveItCan()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 917);
        var owner = world.Players[0];
        var required = Api.Types.Mutation.GetBaseCapitalRequirement(world.CityCurrency);
        var baseCapital = NewAccount(owner.CompanyId, world.CityCurrency, required + 500m);
        (baseCapital.BankBuildingId, baseCapital.IsBaseCapitalDeposit) = (world.BankBuildingId, true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.Add(baseCapital);
            await db.SaveChangesAsync();
        }

        Task<JsonElement> TransferAsync(decimal amount) => TestHelpers.ExecuteGraphQlAsync(
            client, TransferMutation,
            new { input = new { fromBankAccountId = baseCapital.Id, toBankAccountId = owner.AccountA, amount } }, owner.Token);

        Assert.Contains("BASE_CAPITAL_LOCKED", DescribeError(await TransferAsync(501m)));
        Assert.Null(DescribeError(await TransferAsync(500m)));

        async Task SetDemolishedAsync(DateTime? atUtc)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId)).DestroyedAtUtc = atUtc;
            await db.SaveChangesAsync();
        }

        // A demolished bank keeps back what customers are still owed, until they have taken it out.
        var depositor = world.Players[1];
        var deposit = NewAccount(depositor.CompanyId, world.CityCurrency, 200m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (world.BankBuildingId, 0);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.Add(deposit);
            await db.SaveChangesAsync();
        }

        await SetDemolishedAsync(DateTime.UtcNow);
        Assert.Contains("BASE_CAPITAL_LOCKED", DescribeError(await TransferAsync(required - 200m + 1m)));
        Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
            client, TransferMutation,
            new { input = new { fromBankAccountId = deposit.Id, toBankAccountId = depositor.AccountA, amount = 200m } }, depositor.Token)));
        Assert.Null(DescribeError(await TransferAsync(1m)));
        await SetDemolishedAsync(null);

        // After the bank is sold, the seller can take the rest.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var bank = await db.Buildings.SingleAsync(b => b.Id == world.BankBuildingId);
            (bank.CompanyId, bank.TotalDeposits) = (world.Players[1].CompanyId, required - 1m + 7_000m);
            await db.SaveChangesAsync();
        }

        Assert.Null(DescribeError(await TransferAsync(required - 1m)));
        Assert.Equal(7_000m, await TotalDepositsAsync(factory, world.BankBuildingId));

        var putBack = await TestHelpers.ExecuteGraphQlAsync(
            client, TransferMutation,
            new { input = new { fromBankAccountId = owner.AccountA, toBankAccountId = baseCapital.Id, amount = 100m } }, owner.Token);
        Assert.Contains("DEPOSIT_TRANSFER_NOT_SUPPORTED", DescribeError(putBack));
    }

    /// <summary>A bank company can hold a deposit at its own bank after buying it: money comes out, none goes in.</summary>
    [Fact]
    public async Task ADepositAtTheCompanysOwnBank_CannotBeToppedUp()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 919);
        var owner = world.Players[0];
        var deposit = NewAccount(owner.CompanyId, world.CityCurrency, 100m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (world.BankBuildingId, 0);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.Add(deposit);
            await db.SaveChangesAsync();
        }

        var refused = await TestHelpers.ExecuteGraphQlAsync(
            client, TransferMutation,
            new { input = new { fromBankAccountId = owner.AccountA, toBankAccountId = deposit.Id, amount = 10m } }, owner.Token);

        Assert.Contains("DEPOSIT_TRANSFER_NOT_SUPPORTED", DescribeError(refused));

        // Taking it out with no ordinary cash borrows from the central bank and leaves the bank's capital alone.
        var capital = NewAccount(owner.CompanyId, world.CityCurrency, 1_000m);
        (capital.BankBuildingId, capital.IsBaseCapitalDeposit) = (world.BankBuildingId, true);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ordinary = await db.BankAccounts
                .Where(a => a.CompanyId == owner.CompanyId && a.BankBuildingId == null)
                .ToListAsync();
            ordinary.ForEach(account => account.Balance = 0m);
            db.BankAccounts.Add(capital);
            await db.SaveChangesAsync();
        }

        Assert.Null(DescribeError(await TestHelpers.ExecuteGraphQlAsync(
            client, TransferMutation,
            new { input = new { fromBankAccountId = deposit.Id, toBankAccountId = owner.AccountA, amount = 100m } }, owner.Token)));
        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1_000m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == capital.Id)).Balance);
        Assert.Equal(100m, (await after.Buildings.AsNoTracking().SingleAsync(b => b.Id == world.BankBuildingId)).CentralBankDebt);
    }

    [Fact]
    public async Task TheExchange_RefusesADepositForBuyingAndSelling()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 918);
        var owner = world.Players[1];
        var deposit = NewAccount(owner.CompanyId, world.CityCurrency, 9_000_000m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (world.BankBuildingId, 0);
        var unitId = Guid.NewGuid();
        Guid cityId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.Add(deposit);
            cityId = (await db.Buildings.SingleAsync(b => b.Id == owner.Buildings[0])).CityId;
            db.BuildingUnits.Add(new BuildingUnit { Id = unitId, BuildingId = owner.Buildings[0], UnitType = UnitType.Storage, GridX = 3, GridY = 3, Level = 1 });
            db.Inventories.Add(new Inventory { Id = Guid.NewGuid(), BuildingId = owner.Buildings[0], BuildingUnitId = unitId, ResourceTypeId = world.ResourceTypeId, Quantity = 5m, Quality = 0.5m });
            await db.SaveChangesAsync();
        }

        var bought = await RunAsync(client, owner.Token,
            "mutation($input: BuyFromExchangeInput!) { buyFromExchange(input: $input) { success errorCode } }",
            new { input = new { sourceCityId = cityId, resourceTypeId = world.ResourceTypeId, quantity = 1m, targetBuildingUnitId = unitId, bankAccountId = deposit.Id } });
        var sold = await RunAsync(client, owner.Token,
            "mutation($input: SellToExchangeInput!) { sellToExchange(input: $input) { success errorCode } }",
            new { input = new { sourceBuildingUnitId = unitId, resourceTypeId = world.ResourceTypeId, quantity = 1m, bankAccountId = deposit.Id } });

        Assert.Equal("DEPOSIT_ACCOUNT", bought.GetProperty("buyFromExchange").GetProperty("errorCode").GetString());
        Assert.Equal("DEPOSIT_ACCOUNT", sold.GetProperty("sellToExchange").GetProperty("errorCode").GetString());
        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(9_000_000m, (await after.BankAccounts.AsNoTracking().SingleAsync(a => a.Id == deposit.Id)).Balance);
        Assert.Equal(5m, (await after.Inventories.AsNoTracking().SingleAsync(i => i.BuildingUnitId == unitId)).Quantity);
    }

    /// <summary>A charge takes ordinary money first, also from a government bank, base capital last, and never a customer deposit.</summary>
    [Fact]
    public void ACharge_SkipsCustomerDeposits()
    {
        var companyId = Guid.NewGuid();
        var governmentBank = NewAccount(companyId, "EUR", 10m);
        governmentBank.BankBuildingId = Guid.NewGuid();
        var deposit = NewAccount(companyId, "EUR", 500m);
        (deposit.BankBuildingId, deposit.DepositedAtTick) = (Guid.NewGuid(), 0);
        var baseCapital = NewAccount(companyId, "EUR", 900m);
        (baseCapital.BankBuildingId, baseCapital.IsBaseCapitalDeposit) = (Guid.NewGuid(), true);

        var order = Api.Utilities.CompanyBankingService.GetCandidateAccountsForPayment([baseCapital, deposit, governmentBank], "EUR");

        Assert.Equal([governmentBank.Id, baseCapital.Id], order.Select(account => account.Id));
    }
}
