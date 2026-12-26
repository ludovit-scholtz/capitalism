using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// Goods move only when the buyer can pay the whole delivery in the contract's currency. An unpaid tick does not count
    /// down, costs the seller no penalty and tells both sides once.
    /// </summary>
    [Fact]
    public async Task AContractDelivery_StopsAtWhatTheBuyerCanPay()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 935);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var contractId = Guid.NewGuid();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.BuildingUnits.SingleAsync(u => u.BuildingId == buyer.Buildings[0] && u.UnitType == UnitType.Purchase))
                .ResourceTypeId = world.ResourceTypeId;
            var source = await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId);
            source.UnitType = UnitType.B2BSales;
            db.Inventories.Add(new Inventory
            {
                Id = Guid.NewGuid(), BuildingId = source.BuildingId, BuildingUnitId = source.Id,
                ResourceTypeId = world.ResourceTypeId, Quantity = 10m,
            });
            // Not enough in the contract's currency for the two units a tick; money in another currency does not count.
            var accounts = await db.BankAccounts.Where(a => a.CompanyId == buyer.CompanyId).ToListAsync();
            accounts.ForEach(a => a.Balance = a.CurrencyCode == world.CityCurrency ? 0m : 1_000m);
            accounts.First(a => a.CurrencyCode == world.CityCurrency).Balance = 15m;
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = source.Id, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 2m, PricePerUnit = 10m,
                DurationTicks = 5, RemainingTicks = 5, PenaltyRatePercent = 100m, CurrencyCode = world.CityCurrency,
                Status = SupplyContractStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);
        await TickAsync(factory);
        await using (var unpaid = factory.Services.CreateAsyncScope())
        {
            var db = unpaid.ServiceProvider.GetRequiredService<AppDbContext>();
            var idle = await db.SupplyContracts.SingleAsync(c => c.Id == contractId);
            Assert.Equal((0m, 0m, 5), (idle.TotalDeliveredQuantity, idle.TotalPenaltyAmount, idle.RemainingTicks));
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.BankAccounts.FirstAsync(a => a.CompanyId == buyer.CompanyId && a.CurrencyCode == world.CityCurrency)).Balance = 20m;
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await after.SupplyContracts.SingleAsync(c => c.Id == contractId);
        Assert.Equal((2m, 0m, 0m), (contract.TotalDeliveredQuantity, contract.TotalUndeliveredQuantity, contract.TotalPenaltyAmount));
        Assert.Equal(4, contract.RemainingTicks);
        Assert.Equal(2, await after.PlayerNotifications.CountAsync(n => n.RelatedEntityId == contractId
            && n.Type == PlayerNotificationType.SupplyContractWaiting));
        Assert.Equal(20m, await after.LedgerEntries
            .Where(e => e.CompanyId == seller.CompanyId && e.Category == LedgerCategory.SupplyContractRevenue).SumAsync(e => e.Amount));
    }
}
