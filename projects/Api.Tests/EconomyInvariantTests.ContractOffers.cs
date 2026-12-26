using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

public sealed partial class EconomyInvariantTests
{
    /// <summary>Terms that change while an acceptance is being saved make it fail.</summary>
    [Fact]
    public async Task AnAcceptance_LosesToACounterProposalSavedFirst()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var world = await SeedWorldAsync(factory, client, 931);
        var contractId = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var accepting = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        accepting.SupplyContracts.Add(new SupplyContract
        {
            Id = contractId, SellerCompanyId = world.Players[1].CompanyId, BuyerCompanyId = world.Players[2].CompanyId,
            SellerBuildingUnitId = world.Players[1].SalesUnitId, ResourceTypeId = world.ResourceTypeId, QuantityPerTick = 1m,
            PricePerUnit = 10m, CurrencyCode = world.CityCurrency, Status = SupplyContractStatus.Pending,
        });
        await accepting.SaveChangesAsync();

        await using (var other = factory.Services.CreateAsyncScope())
        {
            var countering = other.ServiceProvider.GetRequiredService<AppDbContext>();
            var countered = await countering.SupplyContracts.SingleAsync(c => c.Id == contractId);
            (countered.PricePerUnit, countered.TermsRevision) = (1m, 1);
            await countering.SaveChangesAsync();
        }

        (await accepting.SupplyContracts.SingleAsync(c => c.Id == contractId)).Status = SupplyContractStatus.Active;

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => accepting.SaveChangesAsync());
    }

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

        const string Accept = "mutation($id: UUID!, $rev: Int) { acceptSupplyContract(id: $id, termsRevision: $rev) { contract { status } } }";
        const string Counter = """
            mutation($id: UUID!, $input: CounterProposeSupplyContractInput!) {
              counterProposeSupplyContract(id: $id, input: $input) { contract { awaitingSellerApproval } }
            }
            """;
        async Task<bool> CounterAsync(string token, decimal price, int revision) => (await RunAsync(client, token, Counter,
                new { id = contractId, input = new { pricePerUnit = price, termsRevision = revision } }))
            .GetProperty("counterProposeSupplyContract").GetProperty("contract").GetProperty("awaitingSellerApproval").GetBoolean();
        async Task<string> TryAcceptAsync(string token, int rev) =>
            (await TestHelpers.ExecuteGraphQlAsync(client, Accept, new { id = contractId, rev }, token)).ToString();

        Assert.True(await CounterAsync(buyer.Token, 0.5m, 0));
        Assert.Contains("SUPPLY_CONTRACT_AWAITING_OTHER_SIDE", await TryAcceptAsync(buyer.Token, 1));
        Assert.False(await CounterAsync(seller.Token, 9m, 1));
        Assert.Contains("SUPPLY_CONTRACT_AWAITING_OTHER_SIDE", await TryAcceptAsync(seller.Token, 2));
        // A counter written against older terms would carry the ones its author never saw.
        var outdated = await TestHelpers.ExecuteGraphQlAsync(
            client, Counter, new { id = contractId, input = new { pricePerUnit = 7m, termsRevision = 1 } }, buyer.Token);
        Assert.Contains("SUPPLY_CONTRACT_TERMS_CHANGED", outdated.ToString());
        Assert.True(await CounterAsync(buyer.Token, 8m, 2));

        // The seller last saw an earlier revision, or names none: neither accepts the terms now on the table.
        foreach (var rev in new int?[] { 1, null })
        {
            var stale = await TestHelpers.ExecuteGraphQlAsync(client, Accept, new { id = contractId, rev }, seller.Token);
            Assert.Contains("SUPPLY_CONTRACT_TERMS_CHANGED", stale.ToString());
        }

        // Nor can it be thrown away unread.
        var unread = await TestHelpers.ExecuteGraphQlAsync(client,
            "mutation($id: UUID!) { rejectSupplyContract(id: $id) { success } }", new { id = contractId }, seller.Token);
        Assert.Contains("SUPPLY_CONTRACT_TERMS_CHANGED", unread.ToString());

        var accepted = await RunAsync(client, seller.Token, Accept, new { id = contractId, rev = 3 });

        Assert.Equal(SupplyContractStatus.Active, accepted.GetProperty("acceptSupplyContract").GetProperty("contract").GetProperty("status").GetString());
    }
}
