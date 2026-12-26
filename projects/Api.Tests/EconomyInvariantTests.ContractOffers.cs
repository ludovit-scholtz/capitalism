using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>A counter proposal is accepted by the other side, never by the one who wrote it.</summary>
    [Fact]
    public async Task ACounterProposal_IsAcceptedOnlyByTheOtherSide()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 930);
        var (seller, buyer) = (world.Players[1], world.Players[2]);
        var contractId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.SupplyContracts.Add(new SupplyContract
            {
                Id = contractId, SellerCompanyId = seller.CompanyId, BuyerCompanyId = buyer.CompanyId,
                SellerBuildingUnitId = seller.SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 1m,
                PricePerUnit = 10m, DurationTicks = 25, RemainingTicks = 25, CurrencyCode = world.CityCurrency,
                Status = SupplyContractStatus.Pending,
            });
            await db.SaveChangesAsync();
        }

        const string Accept = "mutation($id: UUID!) { acceptSupplyContract(id: $id) { contract { status } } }";
        const string Counter = """
            mutation($id: UUID!, $input: CounterProposeSupplyContractInput!) {
              counterProposeSupplyContract(id: $id, input: $input) { contract { awaitingSellerApproval } }
            }
            """;
        async Task<bool> CounterAsync(string token, decimal price) => (await RunAsync(client, token, Counter,
                new { id = contractId, input = new { pricePerUnit = price } }))
            .GetProperty("counterProposeSupplyContract").GetProperty("contract").GetProperty("awaitingSellerApproval").GetBoolean();
        async Task<string> TryAcceptAsync(string token) =>
            (await TestHelpers.ExecuteGraphQlAsync(client, Accept, new { id = contractId }, token)).ToString();

        Assert.True(await CounterAsync(buyer.Token, 0.5m));
        Assert.Contains("errors", await TryAcceptAsync(buyer.Token));
        Assert.False(await CounterAsync(seller.Token, 9m));
        Assert.Contains("errors", await TryAcceptAsync(seller.Token));
        Assert.True(await CounterAsync(buyer.Token, 8m));

        var accepted = await RunAsync(client, seller.Token, Accept, new { id = contractId });

        Assert.Equal(SupplyContractStatus.Active, accepted.GetProperty("acceptSupplyContract").GetProperty("contract").GetProperty("status").GetString());
    }
}
