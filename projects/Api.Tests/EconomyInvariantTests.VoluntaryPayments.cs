using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>A seller with only a deposit in the currency gets an ordinary account for the fee; the deposit stays as it is.</summary>
    [Fact]
    public async Task ACancellationFee_ReachesASellerWhoHasOnlyADeposit()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 939);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var (contractId, depositId) = (Guid.NewGuid(), Guid.NewGuid());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BankAccounts.RemoveRange(await db.BankAccounts
                .Where(a => a.CompanyId == seller.CompanyId && a.CurrencyCode == world.CityCurrency).ToListAsync());
            db.BankAccounts.Add(new BankAccount
            {
                Id = depositId, AccountNumber = "7777777777777777", CompanyId = seller.CompanyId, CurrencyCode = world.CityCurrency,
                BankBuildingId = world.BankBuildingId, DepositedAtTick = 1, Balance = 1_000m,
            });
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = seller.SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 1m,
                PricePerUnit = 10m, DurationTicks = 5, RemainingTicks = 5, PenaltyRatePercent = 50m,
                CurrencyCode = world.CityCurrency, Status = SupplyContractStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        await RunAsync(client, buyer.Token, "mutation($id: UUID!) { cancelSupplyContract(id: $id) { success } }", new { id = contractId });

        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1_000m, (await after.BankAccounts.SingleAsync(a => a.Id == depositId)).Balance);
        Assert.Equal(5m, await after.BankAccounts
            .Where(a => a.CompanyId == seller.CompanyId && a.CurrencyCode == world.CityCurrency && a.Id != depositId)
            .SumAsync(a => a.Balance));
    }

    /// <summary>A fee the player chooses to pay is taken from ordinary accounts, never out of a bank deposit.</summary>
    [Fact]
    public async Task ACancellationFee_IsNotTakenFromADeposit()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 938);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var (contractId, depositId) = (Guid.NewGuid(), Guid.NewGuid());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var accounts = await db.BankAccounts.Where(a => a.CompanyId == buyer.CompanyId).ToListAsync();
            accounts.ForEach(a => a.Balance = 0m);
            db.BankAccounts.Add(new BankAccount
            {
                Id = depositId, AccountNumber = "6666666666666666", CompanyId = buyer.CompanyId, CurrencyCode = world.CityCurrency,
                BankBuildingId = world.BankBuildingId, DepositedAtTick = 1, Balance = 1_000m,
            });
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = seller.SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 10m,
                PricePerUnit = 10m, DurationTicks = 5, RemainingTicks = 5, PenaltyRatePercent = 50m,
                CurrencyCode = world.CityCurrency, Status = SupplyContractStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(client,
            "mutation($id: UUID!) { cancelSupplyContract(id: $id) { success } }", new { id = contractId }, buyer.Token);

        Assert.Contains("SUPPLY_CONTRACT_CANCELLATION_FEE_UNPAYABLE", result.GetRawText());
        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1_000m, (await after.BankAccounts.SingleAsync(a => a.Id == depositId)).Balance);
        Assert.Equal(SupplyContractStatus.Active, (await after.SupplyContracts.SingleAsync(c => c.Id == contractId)).Status);
    }
}
