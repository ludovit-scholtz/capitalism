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
    private static readonly TimeSpan ReadBudget = TimeSpan.FromSeconds(30);

    public static RequestDelegate Create(RequestDelegate next) => async context =>
    {
        if (FindMutation(context) is not { } mutation)
        {
            // The schema's execution budget is long so that an action can wait out a slow tick; reads keep the short one.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            limit.CancelAfter(ReadBudget);
            context.RequestAborted = limit.Token;
            await next(context);
            return;
        }

        using var lease = await TickGate.EnterActionAsync(context.RequestAborted);

        // Leaving early covers the whole request, so it is only allowed when nothing else runs after the one field.
        if (mutation.SelectionSet.Selections is [FieldNode])
        {
            TickGate.SetCurrentAction(lease);
        }

        var db = context.RequestServices.GetRequiredService<AppDbContext>();

        // Authentication read the player and wallet before the wait; read them again as the tick left them.
        db.ChangeTracker.Clear();

        // The tick that was waited for may have ended the game, after GameEndedMutationGuardMiddleware let the request in.
        if (await db.GameStates.AsNoTracking().AnyAsync(state => state.GameEnded, context.RequestAborted))
        {
            var refused = OperationResult.FromError(
                ErrorBuilder.New().SetMessage("The game has ended.").SetCode("SHARD_CONCLUDED").Build());

            // 200 like the guard's refusal, so clients read the error instead of treating it as a failed request.
            refused.ContextData = refused.ContextData.SetItem(ExecutionContextData.HttpStatusCode, 200);
            context.Result = refused;
            return;
        }

        await next(context);
    };

    private static OperationDefinitionNode? FindMutation(RequestContext context)
    {
        var operationName = context.Request is OperationRequest request ? request.OperationName : null;
        return context.OperationDocumentInfo.Document?.Definitions
            .OfType<OperationDefinitionNode>()
            .FirstOrDefault(definition => definition.Operation == OperationType.Mutation
                && (string.IsNullOrEmpty(operationName) || definition.Name?.Value == operationName));
    }
}
