using Api.Data;
using System.Diagnostics;
using HotChocolate.Execution;
using HotChocolate.Language;
using Microsoft.EntityFrameworkCore;
using RequestDelegate = HotChocolate.Execution.RequestDelegate;

namespace Api.Utilities;

/// <summary>Runs every GraphQL mutation request inside <see cref="TickGate"/>; queries and subscriptions pass straight through.</summary>
public static class TickGateRequestMiddleware
{
    public const string Key = "TickGate";
    public const int MaxWaiting = 128;
    private const string BusyMessage = "The server was busy processing a tick. Nothing was changed, please try again.";
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(30);
    private static int _waiting;

    public static RequestDelegate Create(RequestDelegate next) => async context =>
    {
        if (FindMutation(context) is not { } mutation)
        {
            await next(context);
            return;
        }

        // Over a WebSocket a mutation would skip the HTTP pipeline's guards and reuse the entities authentication read when
        // the connection opened. No client sends one.
        if (context.RequestServices.GetService<IHttpContextAccessor>()?.HttpContext?.WebSockets.IsWebSocketRequest == true)
        {
            Refuse(context, "Send changes over HTTP, not over a WebSocket.", "MUTATION_OVER_WEBSOCKET");
            return;
        }

        if (AllAre(mutation, MasterOnlyMutations))
        {
            await next(context);
            return;
        }

        // A request mixing the two would hold off the tick for as long as the master server takes.
        if (mutation.SelectionSet.Selections.Any(selection => selection is FieldNode field && MasterOnlyMutations.Contains(field.Name.Value)))
        {
            Refuse(context, "Send this change in a request of its own.", "MIXED_MUTATION");
            return;
        }

        // Each waiting action holds an execution slot and they are all released together, so their number is bounded.
        if (Interlocked.Increment(ref _waiting) > MaxWaiting)
        {
            Interlocked.Decrement(ref _waiting);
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
            Interlocked.Decrement(ref _waiting);
        }

        using var lease = entered;
        TickGate.MarkHeldByCurrentAction();

        // The wait counts against the execution timeout. Refuse before anything runs rather than be cut off half done.
        if (waited.Elapsed > LongestWait && !AllAre(mutation, FromMasterServer))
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

        await next(context);
    };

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

    private static bool AllAre(OperationDefinitionNode mutation, HashSet<string> names) =>
        mutation.SelectionSet.Selections.All(selection => selection is FieldNode field && names.Contains(field.Name.Value));

    private static OperationDefinitionNode? FindMutation(RequestContext context)
    {
        var operationName = context.Request is OperationRequest request ? request.OperationName : null;
        return context.OperationDocumentInfo.Document?.Definitions
            .OfType<OperationDefinitionNode>()
            .FirstOrDefault(definition => definition.Operation == OperationType.Mutation
                && (string.IsNullOrEmpty(operationName) || definition.Name?.Value == operationName));
    }
}
