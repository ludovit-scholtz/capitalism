using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Api.Configuration;
using Api.Data;
using Api.Data.Entities;
using Api.Engine;
using Api.Tests.Infrastructure;
using Api.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Api.Tests;

/// <summary>Player actions wait for a running tick, so money and rows the tick is working on cannot change under it (#782).</summary>
public sealed class TickGateTests
{
    private static readonly TimeSpan Blocked = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    /// <summary>Changes the balance of one account and then stays in the tick until the test lets it go.</summary>
    private sealed class SetBalanceAndWaitPhase(Guid accountId, decimal balance) : ITickPhase
    {
        public TaskCompletionSource Spent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "SpendAndWait";
        public int Order => 1;

        public async Task ProcessAsync(TickContext context)
        {
            var account = await context.Db.BankAccounts.FirstAsync(candidate => candidate.Id == accountId);
            account.Balance = balance;
            Spent.SetResult();
            await Release.Task;
        }
    }

    private static async Task<JsonElement> ExecuteAsync(HttpClient client, string query, object? variables = null, string? token = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/graphql") { Content = JsonContent.Create(new { query, variables }) };
        if (token is not null)
        {
            request.Headers.Authorization = new("Bearer", token);
        }

        var response = await client.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task PaymentDuringATick_WaitsForTheTick_AndCannotSpendTheSameMoneyAgain()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var registered = await ExecuteAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"gate-{Guid.NewGuid():N}@test.com", displayName = "Gate Tester", password = "TestPass123!" } });
        var auth = registered.GetProperty("data").GetProperty("register");
        var token = auth.GetProperty("token").GetString()!;
        var playerId = auth.GetProperty("player").GetProperty("id").GetGuid();

        Guid sourceId, buildingId, buildingAccountId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var city = await db.Cities.FirstAsync(candidate => candidate.Name == "Bratislava");
            var company = new Company { Id = Guid.NewGuid(), PlayerId = playerId, Name = "Gate Co", FoundedAtUtc = DateTime.UtcNow };
            BankAccount Account(decimal balance) => new()
            {
                Id = Guid.NewGuid(),
                AccountNumber = Random.Shared.NextInt64(1_000_000_000_000_000L, 9_999_999_999_999_999L).ToString("D16"),
                CurrencyCode = city.CurrencyCode,
                Balance = balance,
                CompanyId = company.Id,
                CreatedAtUtc = DateTime.UtcNow,
            };

            var source = Account(100m);
            var buildingAccount = Account(0m);
            var building = new Building
            {
                Id = Guid.NewGuid(),
                CompanyId = company.Id,
                CityId = city.Id,
                Type = BuildingType.Factory,
                Name = "Gate Factory",
                BankAccountId = buildingAccount.Id,
            };
            db.AddRange(company, source, buildingAccount, building);
            await db.SaveChangesAsync();
            (sourceId, buildingId, buildingAccountId) = (source.Id, building.Id, buildingAccount.Id);
        }

        var phase = new SetBalanceAndWaitPhase(sourceId, 0m);
        await using var tickScope = factory.Services.CreateAsyncScope();
        var tickDb = tickScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tickBefore = await tickDb.GameStates.AsNoTracking().Select(state => state.CurrentTick).SingleAsync();
        var processor = new TickProcessor(tickDb, [phase], NullLogger<TickProcessor>.Instance);
        var tick = processor.ProcessTickAsync();
        await phase.Spent.Task.WaitAsync(Deadline);

        Task<JsonElement> payment;
        bool waited;
        try
        {
            payment = ExecuteAsync(
                client,
                "mutation($input: FundBuildingBankAccountInput!) { fundBuildingBankAccount(input: $input) { __typename } }",
                new { input = new { buildingId, amount = 100m } },
                token);
            waited = payment != await Task.WhenAny(payment, Task.Delay(Blocked));

            // Reading is not held up.
            var me = await ExecuteAsync(client, "{ me { id } }", token: token).WaitAsync(Deadline);
            Assert.Equal(playerId, me.GetProperty("data").GetProperty("me").GetProperty("id").GetGuid());
        }
        finally
        {
            // A parked tick would hold the gate for every later test.
            phase.Release.SetResult();
            await tick.WaitAsync(Deadline);
        }

        var result = await payment.WaitAsync(Deadline);

        Assert.True(waited, "The payment ran while the tick was still working.");
        Assert.Contains("INSUFFICIENT_COMPANY_CASH", result.GetProperty("errors").ToString());
        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0m, (await after.BankAccounts.SingleAsync(account => account.Id == sourceId)).Balance);
        Assert.Equal(0m, (await after.BankAccounts.SingleAsync(account => account.Id == buildingAccountId)).Balance);
        Assert.Equal(tickBefore + 1, await after.GameStates.Select(state => state.CurrentTick).SingleAsync());
    }

    [Fact]
    public async Task ActionThatWaited_SeesWhatTheTickLeftBehind()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        var registered = await ExecuteAsync(
            client,
            "mutation($input: RegisterInput!) { register(input: $input) { token player { id } } }",
            new { input = new { email = $"gate-{Guid.NewGuid():N}@test.com", displayName = "Gate Tester", password = "TestPass123!" } });
        var auth = registered.GetProperty("data").GetProperty("register");
        var token = auth.GetProperty("token").GetString()!;
        var playerId = auth.GetProperty("player").GetProperty("id").GetGuid();

        Guid walletId;
        var savingsId = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var wallet = await db.BankAccounts.SingleAsync(account => account.PlayerId == playerId && account.CurrencyCode == "USD");
            wallet.Balance = 0m;
            walletId = wallet.Id;
            db.Add(new BankAccount
            {
                Id = savingsId,
                AccountNumber = Random.Shared.NextInt64(1_000_000_000_000_000L, 9_999_999_999_999_999L).ToString("D16"),
                CurrencyCode = "USD",
                PlayerId = playerId,
                CreatedAtUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        // The tick pays 100 into the wallet; a transfer sent meanwhile must be able to use it.
        var phase = new SetBalanceAndWaitPhase(walletId, 100m);
        await using var tickScope = factory.Services.CreateAsyncScope();
        var tickDb = tickScope.ServiceProvider.GetRequiredService<AppDbContext>();
        var tick = new TickProcessor(tickDb, [phase], NullLogger<TickProcessor>.Instance).ProcessTickAsync();
        await phase.Spent.Task.WaitAsync(Deadline);
        const string transfer = "mutation($input: TransferFundsInput!) { transferFunds(input: $input) { amount } }";
        Task<JsonElement> payment;
        try
        {
            var input = new { input = new { fromBankAccountId = walletId, toBankAccountId = savingsId, amount = 100m } };
            payment = ExecuteAsync(client, transfer, input, token);
            await Task.WhenAny(payment, Task.Delay(Blocked));
        }
        finally
        {
            phase.Release.SetResult();
            await tick.WaitAsync(Deadline);
        }

        var result = await payment.WaitAsync(Deadline);
        Assert.False(result.TryGetProperty("errors", out var errors), errors.ToString());

        // A tick that ends the game while an action waits: the action must not run.
        Task<JsonElement> late;
        using (await TickGate.EnterTickAsync().WaitAsync(Deadline))
        {
            late = ExecuteAsync(client, transfer, new { input = new { fromBankAccountId = savingsId, toBankAccountId = walletId, amount = 100m } }, token);
            await Task.WhenAny(late, Task.Delay(Blocked));
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.GameStates.SingleAsync()).GameEnded = true;
            await db.SaveChangesAsync();
        }

        Assert.Contains("SHARD_CONCLUDED", (await late.WaitAsync(Deadline)).GetProperty("errors").ToString());
        await using var verify = factory.Services.CreateAsyncScope();
        var after = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(100m, (await after.BankAccounts.SingleAsync(account => account.Id == savingsId)).Balance);
    }

    [Fact]
    public async Task Mutation_OverAWebSocket_IsRefused()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.Server.CreateWebSocketClient();
        client.SubProtocols.Add("graphql-transport-ws");
        using var socket = await client.ConnectAsync(new Uri(factory.Server.BaseAddress, "graphql"), CancellationToken.None).WaitAsync(Deadline);

        async Task SendAsync(object message) =>
            await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, CancellationToken.None);

        async Task<string> ReceiveAsync()
        {
            var buffer = new byte[16 * 1024];
            var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None).WaitAsync(Deadline);
            return Encoding.UTF8.GetString(buffer, 0, received.Count);
        }

        await SendAsync(new { type = "connection_init" });
        Assert.Contains("connection_ack", await ReceiveAsync());
        var email = $"gate-{Guid.NewGuid():N}@test.com";
        await SendAsync(new
        {
            id = "1",
            type = "subscribe",
            payload = new
            {
                query = "mutation($input: RegisterInput!) { register(input: $input) { token } }",
                variables = new { input = new { email, displayName = "Gate Tester", password = "TestPass123!" } },
            },
        });

        Assert.Contains("MUTATION_OVER_WEBSOCKET", await ReceiveAsync());
        await using var scope = factory.Services.CreateAsyncScope();
        Assert.False(await scope.ServiceProvider.GetRequiredService<AppDbContext>().Players.AnyAsync(player => player.Email == email));
    }

    [Fact]
    public async Task ManyWaitingActions_DoNotQueueReadsBehindTheTick()
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        await ExecuteAsync(client, "{ gameState { currentTick } }").WaitAsync(Deadline);

        List<Task<JsonElement>> actions = [];
        try
        {
            using (await TickGate.EnterTickAsync().WaitAsync(Deadline))
            {
                actions = Enumerable.Range(0, 20).Select(_ => ExecuteAsync(client, "mutation { markAllNotificationsRead }")).ToList();
                await Task.Delay(Blocked);
                await ExecuteAsync(client, "{ gameState { currentTick } }").WaitAsync(Deadline);
                // Past the bound an action is turned away instead of queued, and reads still run.
                actions.AddRange(Enumerable.Range(0, 60).Select(_ => ExecuteAsync(client, "mutation { markAllNotificationsRead }")));
                var expected = actions.Count - WaitingActions.PerAddress;
                using var patience = new CancellationTokenSource(Deadline);
                while (actions.Count(action => action.IsCompleted) < expected)
                {
                    await Task.Delay(100, patience.Token);
                }

                await ExecuteAsync(client, "{ gameState { currentTick } }").WaitAsync(Deadline);
                Assert.Equal(actions.Count - WaitingActions.PerAddress, actions.Count(action => action.IsCompleted));

                var mixed = await ExecuteAsync(client, "mutation { ... on Mutation { markAllGameNewsRead } ...Rest } fragment Rest on Mutation { markAllNotificationsRead }").WaitAsync(Deadline);
                Assert.Contains("MIXED_MUTATION", mixed.GetProperty("errors").ToString());
            }
        }
        finally
        {
            await Task.WhenAll(actions).WaitAsync(Deadline);
        }
    }

    [Fact]
    public void WaitingPlaces_AreSharedOut()
    {
        List<IDisposable> places = [];
        IDisposable? Join(string? player)
        {
            var place = WaitingActions.TryJoin(player, "a");
            if (place is not null)
            {
                places.Add(place);
            }

            return place;
        }

        try
        {
            for (var player = 0; player < WaitingActions.Total / WaitingActions.PerPlayer; player++)
            {
                for (var index = 0; index < WaitingActions.PerPlayer; index++)
                {
                    Assert.NotNull(Join($"player-{player}"));
                }

                Assert.Null(Join($"player-{player}"));
            }

            // The queue is full.
            Assert.Null(Join("newcomer"));
        }
        finally
        {
            places.ForEach(place => place.Dispose());
        }

        using var free = WaitingActions.TryJoin("newcomer", "a");
        Assert.NotNull(free);
    }

    [Theory]
    [InlineData("the-registration-key", false)]
    [InlineData("somebody-elses-key", true)]
    public async Task CallFromTheMaster_PassesAFullQueueOnlyWithItsKey(string key, bool refused)
    {
        await using var factory = new ApiWebApplicationFactory();
        var client = factory.CreateClient();
        await ExecuteAsync(client, "{ gameState { currentTick } }").WaitAsync(Deadline);
        factory.Services.GetRequiredService<IOptions<MasterServerRegistrationOptions>>().Value.RegistrationKey = "the-registration-key";

        List<IDisposable> places = [];
        for (var index = 0; index < WaitingActions.Total; index++)
        {
            places.Add(Assert.IsAssignableFrom<IDisposable>(WaitingActions.TryJoin($"player-{index}", "a")));
        }

        try
        {
            Task<JsonElement> call;
            using (await TickGate.EnterTickAsync().WaitAsync(Deadline))
            {
                call = ExecuteAsync(
                    client,
                    "mutation($input: SyncPersonalAccountNameFromMasterInput!) { syncPersonalAccountNameFromMaster(input: $input) { __typename } }",
                    new { input = new { registrationKey = key, serverKey = "server", playerEmail = "a@b.test", personalAccountName = "A" } });
                await Task.WhenAny(call, Task.Delay(Blocked));
                Assert.Equal(refused, call.IsCompleted);
            }

            Assert.Equal(refused, (await call.WaitAsync(Deadline)).ToString().Contains("TICK_BUSY", StringComparison.Ordinal));
        }
        finally
        {
            places.ForEach(place => place.Dispose());
        }
    }

    [Fact]
    public async Task ActionsRunTogether_AndAWaitingTickComesFirst()
    {
        using var first = await TickGate.EnterActionAsync().WaitAsync(Deadline);
        using var second = await TickGate.EnterActionAsync().WaitAsync(Deadline);

        var tick = TickGate.EnterTickAsync();
        var late = TickGate.EnterActionAsync();
        Assert.False(tick.IsCompleted);
        Assert.False(late.IsCompleted);

        first.Dispose();
        first.Dispose(); // a second dispose must not release the other action's hold
        Assert.NotSame(tick, await Task.WhenAny(tick, Task.Delay(Blocked)));

        Assert.Null(TickGate.TryEnterAction()); // a waiting tick is not jumped
        second.Dispose();
        using (await tick.WaitAsync(Deadline))
        {
            Assert.False(late.IsCompleted);
        }

        using var entered = await late.WaitAsync(Deadline);
    }

    [Fact]
    public async Task CancelledWaits_LeaveTheGateUsable()
    {
        using var cancel = new CancellationTokenSource();
        using (await TickGate.EnterTickAsync().WaitAsync(Deadline))
        {
            var action = TickGate.EnterActionAsync(cancel.Token);
            var tick = TickGate.EnterTickAsync(cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => action);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tick);
        }

        using (await TickGate.EnterActionAsync().WaitAsync(Deadline))
        {
            using var waiting = new CancellationTokenSource();
            var tick = TickGate.EnterTickAsync(waiting.Token);
            waiting.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tick);
            using var another = await TickGate.EnterActionAsync().WaitAsync(Deadline);
        }

        using (await TickGate.EnterTickAsync().WaitAsync(Deadline))
        {
            Assert.Null(TickGate.TryEnterAction());
        }

        using var free = TickGate.TryEnterAction();
        Assert.NotNull(free);
    }
}
