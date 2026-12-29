using Api.Data;
using HotChocolate.Execution;
using HotChocolate.Language;
using Microsoft.EntityFrameworkCore;
using RequestDelegate = HotChocolate.Execution.RequestDelegate;

namespace Api.Utilities;

/// <summary>Runs every GraphQL mutation request inside <see cref="TickGate"/>; queries and subscriptions pass straight through.</summary>
public static class TickGateRequestMiddleware
{
    public const string Key = "TickGate";

    public static RequestDelegate Create(RequestDelegate next) => async context =>
    {
        if (FindMutation(context) is not { } mutation || OnlyCallsAnotherServer(mutation))
        {
            await next(context);
            return;
        }

        using var lease = await TickGate.EnterActionAsync(context.RequestAborted);

        var db = context.RequestServices.GetRequiredService<AppDbContext>();

        // Authentication read the player and wallet before the wait; read them again as the tick left them.
        // Not on a WebSocket, whose operations may run side by side in one scope.
        if (context.RequestServices.GetService<IHttpContextAccessor>()?.HttpContext?.WebSockets.IsWebSocketRequest != true)
        {
            db.ChangeTracker.Clear();
        }

        // The tick that was waited for may have ended the game, after GameEndedMutationGuardMiddleware let the request in.
        var ended = await db.GameStates.AsNoTracking()
            .Where(state => state.GameEnded)
            .Select(state => new { state.WinnerDisplayName })
            .FirstOrDefaultAsync(context.RequestAborted);
        if (ended is not null)
        {
            var winner = string.IsNullOrWhiteSpace(ended.WinnerDisplayName) ? "A player" : ended.WinnerDisplayName;
            var refused = OperationResult.FromError(
                ErrorBuilder.New().SetMessage($"The game has ended. {winner} has won!").SetCode("SHARD_CONCLUDED").Build());

            // 200 like the guard's refusal, so clients read the error instead of treating it as a failed request.
            refused.ContextData = refused.ContextData.SetItem(ExecutionContextData.HttpStatusCode, 200);
            context.Result = refused;
            return;
        }

        await next(context);
    };

    // These write nothing in the game database, and waiting for the master server must not hold up the tick.
    private static readonly HashSet<string> MasterOnlyMutations =
    [
        "markGameNewsRead", "markAllGameNewsRead", "upsertGameNewsEntry", "assignGlobalGameAdminRole", "removeGlobalGameAdminRole",
    ];

    private static bool OnlyCallsAnotherServer(OperationDefinitionNode mutation) =>
        mutation.SelectionSet.Selections.All(selection => selection is FieldNode field && MasterOnlyMutations.Contains(field.Name.Value));

    private static OperationDefinitionNode? FindMutation(RequestContext context)
    {
        var operationName = context.Request is OperationRequest request ? request.OperationName : null;
        return context.OperationDocumentInfo.Document?.Definitions
            .OfType<OperationDefinitionNode>()
            .FirstOrDefault(definition => definition.Operation == OperationType.Mutation
                && (string.IsNullOrEmpty(operationName) || definition.Name?.Value == operationName));
    }
}
