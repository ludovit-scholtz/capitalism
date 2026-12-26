using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>A vendor lock is the owner's order, so it does not pass to the buyer, not even from a queued configuration.</summary>
    [Fact]
    public async Task ASoldBuilding_DropsTheSellersVendorLocks_IncludingQueuedOnes()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 925);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var (buildingId, vendorId) = (seller.Buildings[0], world.Players[3].CompanyId);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.BuildingUnits.SingleAsync(u => u.BuildingId == buildingId && u.UnitType == UnitType.Purchase)).VendorLockCompanyId = vendorId;
            var plan = new BuildingConfigurationPlan { Id = Guid.NewGuid(), BuildingId = buildingId, AppliesAtTick = 1_000, TotalTicksRequired = 1 };
            db.BuildingConfigurationPlans.Add(plan);
            db.BuildingConfigurationPlanUnits.Add(new BuildingConfigurationPlanUnit
            {
                Id = Guid.NewGuid(), BuildingConfigurationPlanId = plan.Id, UnitType = UnitType.Purchase, VendorLockCompanyId = vendorId,
            });
            await db.SaveChangesAsync();
        }

        await RunAsync(client, seller.Token,
            "mutation($input: SetBuildingForSaleInput!) { setBuildingForSale(input: $input) { id } }",
            new { input = new { buildingId, isForSale = true, askingPrice = 500_000m } });
        var offer = (await RunAsync(client, buyer.Token,
            "mutation($input: MakeOfferOnBuildingInput!) { makeOfferOnBuilding(input: $input) { id offerVersion } }",
            new { input = new { buildingId, buyerCompanyId = buyer.CompanyId, offeredPrice = 500_000m } }))
            .GetProperty("makeOfferOnBuilding");
        await RunAsync(client, seller.Token,
            "mutation($input: AcceptBuildingOfferInput!) { acceptBuildingOffer(input: $input) { building { id } } }",
            new { input = new { offerId = offer.GetProperty("id").GetString(), offerVersion = offer.GetProperty("offerVersion").GetString() } });

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(buyer.CompanyId, (await after.Buildings.AsNoTracking().SingleAsync(b => b.Id == buildingId)).CompanyId);
        Assert.False(await after.BuildingUnits.AnyAsync(u => u.BuildingId == buildingId && u.VendorLockCompanyId != null));
        Assert.False(await after.BuildingConfigurationPlanUnits.AnyAsync(u => u.VendorLockCompanyId != null));
    }
}
