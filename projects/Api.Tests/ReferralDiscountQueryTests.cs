using Api.Data;
using Api.Data.Entities;
using Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>The purchase screen needs to know whether the player pays the referred price.</summary>
public sealed class ReferralDiscountQueryTests
{
    [Fact]
    public async Task OnlyAReferredPlayer_HasThePurchaseDiscount()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var players = new List<(string Token, Guid Id)>();
        for (var i = 0; i < 2; i++)
        {
            var registered = await TestHelpers.ExecuteGraphQlAsync(
                client,
                "mutation($input: RegisterInput!) { register(input: $input) { token } }",
                new { input = new { email = $"referral-{Guid.NewGuid():N}@example.com", displayName = $"Player {i}", password = "TestPass123!" } });
            var token = registered.GetProperty("data").GetProperty("register").GetProperty("token").GetString()!;
            var me = await TestHelpers.ExecuteGraphQlAsync(client, "{ me { id } }", token: token);
            players.Add((token, me.GetProperty("data").GetProperty("me").GetProperty("id").GetGuid()));
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var code = new ReferralCode { Id = Guid.NewGuid(), Code = "FRIEND", CreatorPlayerId = players[0].Id };
            db.AddRange(code, new ReferralRegistration { Id = Guid.NewGuid(), ReferralCodeId = code.Id, ReferredPlayerId = players[1].Id });
            await db.SaveChangesAsync();
        }

        async Task<bool> HasDiscountAsync(string? token)
        {
            var result = await TestHelpers.ExecuteGraphQlAsync(client, "{ myReferralProgram { hasPurchaseDiscount } }", token: token);
            return result.GetProperty("data").GetProperty("myReferralProgram").GetProperty("hasPurchaseDiscount").GetBoolean();
        }

        Assert.False(await HasDiscountAsync(players[0].Token));
        Assert.True(await HasDiscountAsync(players[1].Token));
        var anonymous = await TestHelpers.ExecuteGraphQlAsync(client, "{ myReferralProgram { hasPurchaseDiscount } }");
        Assert.True(anonymous.TryGetProperty("errors", out _));
    }
}
