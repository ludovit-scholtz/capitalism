using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>
    /// A buyer without a purchasing unit costs the seller nothing and the contract waits. Changing the sales unit into
    /// something else ends the contract and tells the buyer.
    /// </summary>
    [Fact]
    public async Task AContract_WaitsWithoutABuyerUnit_AndEndsWithTheSalesUnit()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 936);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var contractId = Guid.NewGuid();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var buyerUnits = await db.BuildingUnits.Where(u => u.Building.CompanyId == buyer.CompanyId && u.UnitType == UnitType.Purchase).ToListAsync();
            buyerUnits.ForEach(u => u.ResourceTypeId = null);
            var source = await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId);
            source.UnitType = UnitType.B2BSales;
            db.Inventories.Add(new Inventory
            {
                Id = Guid.NewGuid(), BuildingId = source.BuildingId, BuildingUnitId = source.Id,
                ResourceTypeId = world.ResourceTypeId, Quantity = 10m,
            });
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = source.Id, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 1m, PricePerUnit = 1m,
                DurationTicks = 5, RemainingTicks = 5, PenaltyRatePercent = 100m, CurrencyCode = world.CityCurrency,
                Status = SupplyContractStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var waiting = await db.SupplyContracts.SingleAsync(c => c.Id == contractId);
            Assert.Equal((0m, 0m, 5), (waiting.TotalDeliveredQuantity, waiting.TotalPenaltyAmount, waiting.RemainingTicks));
            var buildingId = (await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId)).BuildingId;
            var plan = new BuildingConfigurationPlan { Id = Guid.NewGuid(), BuildingId = buildingId, AppliesAtTick = 0, TotalTicksRequired = 0 };
            db.BuildingConfigurationPlans.Add(plan);
            var unit = await db.BuildingUnits.SingleAsync(u => u.Id == seller.SalesUnitId);
            db.BuildingConfigurationPlanUnits.Add(new BuildingConfigurationPlanUnit
            {
                Id = Guid.NewGuid(), BuildingConfigurationPlanId = plan.Id, UnitType = UnitType.Storage,
                GridX = unit.GridX, GridY = unit.GridY, Level = 1, IsChanged = true, AppliesAtTick = 0,
            });
            await db.SaveChangesAsync();
        }

        await TickAsync(factory);

        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(SupplyContractStatus.Cancelled, (await after.SupplyContracts.SingleAsync(c => c.Id == contractId)).Status);
        Assert.True(await after.PlayerNotifications.AnyAsync(n => n.RelatedEntityId == contractId
            && n.Type == PlayerNotificationType.SupplyContractEnded));
    }
}
