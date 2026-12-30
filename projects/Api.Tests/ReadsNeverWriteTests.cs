using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text;
using System.Text.Json;

namespace Api.Tests;

/// <summary>Queries leave the stored data alone; startup and the tick do the repairs.</summary>
public sealed class ReadsNeverWriteTests
{
    [Fact]
    public async Task CityLots_ShowsWhatIsStored_WithoutRepairingIt()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cityId = (await db.Cities.SingleAsync(city => city.Name == "Bratislava")).Id;
        db.BuildingLots.RemoveRange(db.BuildingLots.Where(lot => lot.CityId == cityId));
        db.CityResources.RemoveRange(db.CityResources.Where(resource => resource.CityId == cityId));
        await db.SaveChangesAsync();

        var content = new StringContent(
            JsonSerializer.Serialize(new { query = "query($cityId: UUID!) { cityLots(cityId: $cityId) { id } }", variables = new { cityId } }),
            Encoding.UTF8, "application/json");
        var body = await (await client.PostAsync("/graphql", content)).Content.ReadAsStringAsync();

        Assert.Equal(0, JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("cityLots").GetArrayLength());
        Assert.False(await db.BuildingLots.AnyAsync(lot => lot.CityId == cityId));
        Assert.False(await db.CityResources.AnyAsync(resource => resource.CityId == cityId));
    }

    [Fact]
    public void QuoteStore_HandsAQuoteOnlyToItsPlayer_AndOnlyOnce()
    {
        var store = new FxQuoteStore();
        var quote = Quote(Guid.NewGuid(), DateTime.UtcNow);
        store.Add(quote);

        Assert.Null(store.Take(quote.Nonce, Guid.NewGuid()));
        Assert.Same(quote, store.Take(quote.Nonce, quote.PlayerId));
        Assert.Null(store.Take(quote.Nonce, quote.PlayerId));
        Assert.True(store.IsTaken(quote.Nonce, quote.PlayerId));
    }

    [Fact]
    public void QuoteStore_KeepsOnlyTheNewestQuotesOfAPlayer()
    {
        var store = new FxQuoteStore();
        var player = Guid.NewGuid();
        var quotes = Enumerable.Range(0, 51).Select(second => Quote(player, DateTime.UtcNow.AddSeconds(second))).ToList();
        quotes.ForEach(store.Add);

        Assert.Null(store.Take(quotes[0].Nonce, player));
        Assert.NotNull(store.Take(quotes[1].Nonce, player));
        Assert.NotNull(store.Take(quotes[^1].Nonce, player));
    }

    private static FxQuoteNonce Quote(Guid playerId, DateTime issuedAt) =>
        new() { Id = Guid.NewGuid(), PlayerId = playerId, Nonce = Guid.NewGuid(), IssuedAtUtc = issuedAt };
}
