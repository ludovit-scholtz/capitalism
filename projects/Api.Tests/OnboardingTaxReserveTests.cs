using Api.Data;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Api.Tests;

/// <summary>The founder contribution never spends money the player holds back for tax (#766).</summary>
public sealed class OnboardingTaxReserveTests
{
    [Fact]
    public async Task FoundingTheStarterCompany_LeavesTheTaxReserveUntouched()
    {
        await using var factory = new ApiWebApplicationFactory();
        using var client = factory.CreateClient();
        var registered = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = "reserve-founder@test.com", displayName = "Reserve Founder", password = "Password1!" } });
        var payload = registered.GetProperty("data").GetProperty("register");
        var (token, playerId) = (payload.GetProperty("token").GetString()!, payload.GetProperty("player").GetProperty("id").GetGuid());

        Guid cityId, lotId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var player = await db.Players.SingleAsync(candidate => candidate.Id == playerId);
            player.PersonalTaxReserve = 3_000m;
            cityId = (await db.Cities.SingleAsync(city => city.Name == "Bratislava")).Id;
            lotId = (await db.BuildingLots.OrderBy(lot => lot.Id)
                .FirstAsync(lot => lot.CityId == cityId && lot.OwnerCompanyId == null && lot.SuitableTypes.Contains("FACTORY"))).Id;
            await db.SaveChangesAsync();
        }

        var started = await TestHelpers.ExecuteGraphQlAsync(
            client,
            "mutation($input: StartOnboardingCompanyInput!) { startOnboardingCompany(input: $input) { company { id } } }",
            new { input = new { industry = "FURNITURE", cityId, ipoRaiseTarget = 400_000, companyName = "Reserve Co", factoryLotId = lotId } },
            token);
        Assert.False(started.TryGetProperty("errors", out var errors), errors.ToString());

        var me = await TestHelpers.ExecuteGraphQlAsync(client, "{ me { personalCash personalTaxReserve } }", null, token);
        var own = me.GetProperty("data").GetProperty("me");
        Assert.Equal((3_000m, 3_000m), (own.GetProperty("personalCash").GetDecimal(), own.GetProperty("personalTaxReserve").GetDecimal()));

        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(3_000m, await PersonalBankAccountService.GetGrossCashAsync(after, playerId));
    }
}
