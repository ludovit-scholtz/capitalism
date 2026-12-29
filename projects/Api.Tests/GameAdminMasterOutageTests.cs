using System.Security.Claims;
using Api.Configuration;
using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Api.Tests;

/// <summary>A local admin keeps dashboard access while the master server cannot be reached (#782).</summary>
public sealed class GameAdminMasterOutageTests
{
    private sealed class UnreachableMaster : HttpMessageHandler, IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("unreachable");
    }

    [Theory]
    [InlineData(PlayerRole.Admin)]
    [InlineData(PlayerRole.Player)]
    public async Task AccessLookup_WithoutAMaster_FallsBackToTheLocalRoleOnly(string role)
    {
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseInMemoryDatabase($"admin-{Guid.NewGuid()}").Options);
        var player = new Player { Id = Guid.NewGuid(), Email = "a@b.test", DisplayName = "A", Role = role, CreatedAtUtc = DateTime.UtcNow };
        db.Players.Add(player);
        await db.SaveChangesAsync();
        var service = new GameAdminAuthorizationService(new MasterGameAdministrationService(
            new UnreachableMaster(),
            Options.Create(new MasterServerRegistrationOptions
            {
                RegistrationEnabled = true,
                ApiUrl = "http://master.test/graphql",
                RegistrationKey = "key",
                ServerKey = "server",
                DisplayName = "Server",
                BackendUrl = "http://game.test",
                FrontendUrl = "http://game.test",
            })));
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, player.Id.ToString())], "test"));

        if (role == PlayerRole.Admin)
        {
            var access = await service.GetAccessContextAsync(db, principal);
            Assert.True(access.CanAccessAdminDashboard);
            Assert.False(access.IsRootAdministrator);
        }
        else
        {
            var refused = await Assert.ThrowsAsync<HotChocolate.GraphQLException>(() => service.GetAccessContextAsync(db, principal));
            Assert.Equal("MASTER_UNAVAILABLE", refused.Errors[0].Code);
        }
    }
}
