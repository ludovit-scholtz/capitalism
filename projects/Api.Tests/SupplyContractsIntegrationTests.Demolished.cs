using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class SupplyContractsIntegrationTests
{
    [Fact]
    public async Task ADemolishedSourceBuilding_EndsTheContractWithoutAPenalty()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();

        var sellerToken = await RegisterAndGetTokenAsync(client, $"supply-ruin-seller-{Guid.NewGuid():N}@example.com");
        var buyerToken = await RegisterAndGetTokenAsync(client, $"supply-ruin-buyer-{Guid.NewGuid():N}@example.com");
        var sellerPlayerId = await GetMeIdAsync(client, sellerToken);
        var buyerPlayerId = await GetMeIdAsync(client, buyerToken);
        var seeded = await SeedSupplyContextAsync(factory, sellerPlayerId, buyerPlayerId, withBuyerPurchaseUnit: true, sellerInventoryQuantity: 1000m);
        var contractId = await ProposeContractAsync(client, sellerToken, seeded);
        await ExecuteGraphQlAsync(client, "mutation($id: UUID!) { acceptSupplyContract(id: $id) { success } }", new { id = contractId }, buyerToken);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var unit = await db.BuildingUnits.Include(u => u.Building).SingleAsync(u => u.Id == seeded.SellerB2BUnitId);
            unit.Building.DestroyedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        await ProcessTickAsync(factory);

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var after = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await after.SupplyContracts.SingleAsync(item => item.Id == contractId);
        Assert.Equal(SupplyContractStatus.Cancelled, contract.Status);
        Assert.Equal(0m, contract.TotalPenaltyAmount);
        Assert.Equal(0m, contract.TotalDeliveredQuantity);
        Assert.True(await after.PlayerNotifications.AnyAsync(
            n => n.PlayerId == buyerPlayerId && n.Type == PlayerNotificationType.SupplyContractEnded));
    }

    [Fact]
    public async Task ADemolishedBuilding_CannotBeListedForSale()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();

        var sellerToken = await RegisterAndGetTokenAsync(client, $"supply-relist-seller-{Guid.NewGuid():N}@example.com");
        var buyerToken = await RegisterAndGetTokenAsync(client, $"supply-relist-buyer-{Guid.NewGuid():N}@example.com");
        var sellerPlayerId = await GetMeIdAsync(client, sellerToken);
        var buyerPlayerId = await GetMeIdAsync(client, buyerToken);
        var seeded = await SeedSupplyContextAsync(factory, sellerPlayerId, buyerPlayerId, withBuyerPurchaseUnit: true, sellerInventoryQuantity: 10m);
        Guid buildingId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var unit = await db.BuildingUnits.Include(u => u.Building).SingleAsync(u => u.Id == seeded.SellerB2BUnitId);
            unit.Building.DestroyedAtUtc = DateTime.UtcNow;
            buildingId = unit.BuildingId;
            await db.SaveChangesAsync();
        }

        var result = await ExecuteGraphQlAsync(client,
            "mutation($input: SetBuildingForSaleInput!) { setBuildingForSale(input: $input) { id } }",
            new { input = new { buildingId, isForSale = true, askingPrice = 1_000_000m } }, sellerToken);

        Assert.Contains("BUILDING_ALREADY_DESTROYED", result.GetRawText());
    }

    [Fact]
    public async Task StartupRepair_EndsOffersOfAnEarlierDemolition()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();

        var sellerToken = await RegisterAndGetTokenAsync(client, $"supply-old-seller-{Guid.NewGuid():N}@example.com");
        var buyerToken = await RegisterAndGetTokenAsync(client, $"supply-old-buyer-{Guid.NewGuid():N}@example.com");
        var sellerPlayerId = await GetMeIdAsync(client, sellerToken);
        var buyerPlayerId = await GetMeIdAsync(client, buyerToken);
        var seeded = await SeedSupplyContextAsync(factory, sellerPlayerId, buyerPlayerId, withBuyerPurchaseUnit: true, sellerInventoryQuantity: 10m);
        var contractId = await ProposeContractAsync(client, sellerToken, seeded);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var unit = await db.BuildingUnits.Include(u => u.Building).SingleAsync(u => u.Id == seeded.SellerB2BUnitId);
        unit.Building.DestroyedAtUtc = DateTime.UtcNow;
        unit.Building.IsUnderConstruction = true;
        await db.SaveChangesAsync();

        await AppDbInitializer.RetireRuinSalesAsync(db);
        await AppDbInitializer.RetireRuinSalesAsync(db);

        Assert.False(unit.Building.IsUnderConstruction);
        Assert.Equal(SupplyContractStatus.Cancelled, (await db.SupplyContracts.SingleAsync(c => c.Id == contractId)).Status);
        Assert.Equal(1, await db.PlayerNotifications.CountAsync(
            n => n.PlayerId == buyerPlayerId && n.Type == PlayerNotificationType.SupplyContractEnded));
    }

    [Fact]
    public async Task DemolishingTheSourceBuilding_EndsAPendingOffer()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();

        var sellerToken = await RegisterAndGetTokenAsync(client, $"supply-offer-seller-{Guid.NewGuid():N}@example.com");
        var buyerToken = await RegisterAndGetTokenAsync(client, $"supply-offer-buyer-{Guid.NewGuid():N}@example.com");
        var sellerPlayerId = await GetMeIdAsync(client, sellerToken);
        var buyerPlayerId = await GetMeIdAsync(client, buyerToken);
        var seeded = await SeedSupplyContextAsync(factory, sellerPlayerId, buyerPlayerId, withBuyerPurchaseUnit: true, sellerInventoryQuantity: 10m);
        var contractId = await ProposeContractAsync(client, sellerToken, seeded);
        Guid buildingId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            buildingId = (await db.BuildingUnits.SingleAsync(u => u.Id == seeded.SellerB2BUnitId)).BuildingId;
        }

        var result = await ExecuteGraphQlAsync(client,
            "mutation($input: DestroyBuildingInput!) { destroyBuilding(input: $input) { buildingId } }",
            new { input = new { buildingId } }, sellerToken);
        Assert.False(result.TryGetProperty("errors", out _), result.GetRawText());

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var after = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(SupplyContractStatus.Cancelled, (await after.SupplyContracts.SingleAsync(c => c.Id == contractId)).Status);
        Assert.True(await after.PlayerNotifications.AnyAsync(
            n => n.PlayerId == buyerPlayerId && n.Type == PlayerNotificationType.SupplyContractEnded));
    }
}
