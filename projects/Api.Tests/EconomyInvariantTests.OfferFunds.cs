using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>Money in a bank deposit cannot back a building offer; ordinary accounts can.</summary>
    [Fact]
    public async Task ABuildingOffer_DoesNotDrawOnDeposits()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 937);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var (buildingId, depositId) = (seller.Buildings[0], Guid.NewGuid());

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var building = await db.Buildings.SingleAsync(b => b.Id == buildingId);
            (building.IsForSale, building.AskingPrice) = (true, 500m);
            var accounts = await db.BankAccounts.Where(a => a.CompanyId == buyer.CompanyId).ToListAsync();
            accounts.ForEach(a => a.Balance = 0m);
            db.BankAccounts.Add(new BankAccount
            {
                Id = depositId, AccountNumber = "5555555555555555", CompanyId = buyer.CompanyId, CurrencyCode = world.CityCurrency,
                BankBuildingId = world.BankBuildingId, DepositedAtTick = 1, Balance = 1_000m,
            });
            await db.SaveChangesAsync();
        }

        var result = await TestHelpers.ExecuteGraphQlAsync(client,
            "mutation($input: MakeOfferOnBuildingInput!) { makeOfferOnBuilding(input: $input) { id } }",
            new { input = new { buildingId, buyerCompanyId = buyer.CompanyId, offeredPrice = 500m } }, buyer.Token);

        Assert.Contains("INSUFFICIENT_FUNDS", result.GetRawText());
        await using var check = factory.Services.CreateAsyncScope();
        var after = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1_000m, (await after.BankAccounts.SingleAsync(a => a.Id == depositId)).Balance);
        Assert.False(await after.BuildingSaleOffers.AnyAsync(o => o.BuildingId == buildingId));
    }
}
