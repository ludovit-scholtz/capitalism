using Api.Configuration;
using Api.Data;
using System.Diagnostics;
using System.Security.Claims;
using HotChocolate.Execution;
using HotChocolate.Language;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RequestDelegate = HotChocolate.Execution.RequestDelegate;

namespace Api.Utilities;

/// <summary>Runs every GraphQL mutation request inside <see cref="TickGate"/>; queries and subscriptions pass straight through.</summary>
public static class TickGateRequestMiddleware
{
    public const string Key = "TickGate";
    public const int MaxRunning = 64;
    private const string BusyMessage = "The server was busy processing a tick. Nothing was changed, please try again.";
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);
    private static readonly SemaphoreSlim Running = new(MaxRunning, MaxRunning);

    public static RequestDelegate Create(RequestDelegate next) => async context =>
    {
        if (FindMutation(context) is not { } mutation)
        {
            await RunAsync(next, context);
            return;
        }

        // Over a WebSocket a mutation would skip the HTTP pipeline's guards and reuse the entities authentication read when
        // the connection opened. No client sends one.
        if (context.RequestServices.GetService<IHttpContextAccessor>()?.HttpContext?.WebSockets.IsWebSocketRequest == true)
        {
            Refuse(context, "Send changes over HTTP, not over a WebSocket.", "MUTATION_OVER_WEBSOCKET");
            return;
        }

        var fields = RootFields(context, mutation.SelectionSet, []).Where(name => name != "__typename").ToList();
        if (fields.Count > 0 && fields.All(MasterOnlyMutations.Contains))
        {
            await RunAsync(next, context);
            return;
        }

        // A request mixing the two would hold off the tick for as long as the master server takes.
        if (fields.Any(MasterOnlyMutations.Contains))
        {
            Refuse(context, "Send this change in a request of its own.", "MIXED_MUTATION");
            return;
        }

        // Calls from the master are not queued or refused, as it does not resend them. Only with the registration key: the field
        // name alone would let anybody past the bounds.
        var fromMaster = fields.Count > 0 && fields.All(FromMasterServer.Contains) && CarriesRegistrationKey(context, mutation);
        var http = context.RequestServices.GetService<IHttpContextAccessor>()?.HttpContext;
        var user = http?.User;
        var playerId = user?.Identity?.IsAuthenticated == true ? user.FindFirstValue(ClaimTypes.NameIdentifier) : null;
        var place = fromMaster ? null : WaitingActions.TryJoin(playerId, http?.Connection.RemoteIpAddress?.ToString() ?? "unknown");
        if (!fromMaster && place is null)
        {
            Refuse(context, BusyMessage, "TICK_BUSY");
            return;
        }

        var waited = Stopwatch.StartNew();
        TickGate.Lease entered;
        try
        {
            entered = await TickGate.EnterActionAsync(context.RequestAborted);
        }
        finally
        {
            place?.Dispose();
        }

        using var lease = entered;
        TickGate.MarkHeldByCurrentAction();

        // The wait counts against the execution timeout. Refuse before anything runs rather than be cut off half done.
        if (waited.Elapsed > LongestWait && !fromMaster)
        {
            Refuse(context, BusyMessage, "TICK_BUSY");
            return;
        }

        var db = context.RequestServices.GetRequiredService<AppDbContext>();

        // Authentication read the player and wallet before the wait; read them again as the tick left them.
        db.ChangeTracker.Clear();

        // The tick that was waited for may have ended the game, after GameEndedMutationGuardMiddleware let the request in.
        var ended = await db.GameStates.AsNoTracking()
            .Where(state => state.GameEnded)
            .Select(state => new { state.WinnerDisplayName })
            .FirstOrDefaultAsync(context.RequestAborted);
        if (ended is not null)
        {
            var winner = string.IsNullOrWhiteSpace(ended.WinnerDisplayName) ? "A player" : ended.WinnerDisplayName;
            Refuse(context, $"The game has ended. {winner} has won!", "SHARD_CONCLUDED");
            return;
        }

        await RunAsync(next, context);
    };

    // The execution limit of the server is high enough to park waiting actions, so what actually runs is bounded here: each
    // running request may take a database connection, and the pool is shared with the tick.
    private static async Task RunAsync(RequestDelegate next, RequestContext context)
    {
        await Running.WaitAsync(context.RequestAborted);
        try
        {
            await next(context);
        }
        finally
        {
            Running.Release();
        }
    }

    // 200 like the guard's refusal, so clients read the error instead of treating it as a failed request.
    private static void Refuse(RequestContext context, string message, string code)
    {
        var refused = OperationResult.FromError(ErrorBuilder.New().SetMessage(message).SetCode(code).Build());
        refused.ContextData = refused.ContextData.SetItem(ExecutionContextData.HttpStatusCode, 200);
        context.Result = refused;
    }

    // These write nothing a tick reads, so they skip the gate; waiting for the master server must not hold up the tick.
    private static readonly HashSet<string> MasterOnlyMutations =
    [
        "markGameNewsRead", "markAllGameNewsRead", "upsertGameNewsEntry", "assignGlobalGameAdminRole", "removeGlobalGameAdminRole",
        "postBridgedChatMessage", // only adds a chat message, which no tick touches
    ];

    // The master server sends these once and does not retry, so they are not refused after a long wait.
    private static readonly HashSet<string> FromMasterServer =
    [
        "syncPersonalAccountNameFromMaster", "purgePlayerAccountFromMaster",
    ];

    /// <summary>The names of the fields the mutation runs, with fragments expanded.</summary>
    private static IEnumerable<string> RootFields(RequestContext context, SelectionSetNode selections, HashSet<string> spread)
    {
        foreach (var selection in selections.Selections)
        {
            var nested = selection switch
            {
                InlineFragmentNode inline => RootFields(context, inline.SelectionSet, spread),
                FragmentSpreadNode reference when spread.Add(reference.Name.Value) => context.OperationDocumentInfo.Document!.Definitions
                    .OfType<FragmentDefinitionNode>()
                    .Where(fragment => fragment.Name.Value == reference.Name.Value)
                    .SelectMany(fragment => RootFields(context, fragment.SelectionSet, spread)),
                FieldNode field => [field.Name.Value],
                _ => [],
            };

            foreach (var name in nested)
            {
                yield return name;
            }
        }
    }

    private static bool CarriesRegistrationKey(RequestContext context, OperationDefinitionNode mutation)
    {
        var key = context.RequestServices.GetRequiredService<IOptions<MasterServerRegistrationOptions>>().Value.RegistrationKey?.Trim();
        return !string.IsNullOrEmpty(key)
            && context.VariableValues
                .SelectMany(variables => variables)
                .Select(variable => variable.Value.ToString())
                .Append(mutation.ToString())
                .Any(text => text?.Contains($"\"{key}\"", StringComparison.Ordinal) == true);
    }

    private static OperationDefinitionNode? FindMutation(RequestContext context)
    {
        var operationName = context.Request is OperationRequest request ? request.OperationName : null;
        return context.OperationDocumentInfo.Document?.Definitions
            .OfType<OperationDefinitionNode>()
            .FirstOrDefault(definition => definition.Operation == OperationType.Mutation
                && (string.IsNullOrEmpty(operationName) || definition.Name?.Value == operationName));
    }
}
