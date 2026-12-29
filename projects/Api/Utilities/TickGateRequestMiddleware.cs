using HotChocolate.Execution;
using HotChocolate.Language;
using RequestDelegate = HotChocolate.Execution.RequestDelegate;

namespace Api.Utilities;

/// <summary>Runs every GraphQL mutation request inside <see cref="TickGate"/>; queries and subscriptions pass straight through.</summary>
public static class TickGateRequestMiddleware
{
    public const string Key = "TickGate";

    public static RequestDelegate Create(RequestDelegate next) => async context =>
    {
        if (!IsMutation(context))
        {
            await next(context);
            return;
        }

        using var lease = await TickGate.EnterActionAsync(context.RequestAborted);
        TickGate.SetCurrentAction(lease);
        await next(context);
    };

    private static bool IsMutation(RequestContext context)
    {
        var operationName = context.Request is OperationRequest request ? request.OperationName : null;
        return context.OperationDocumentInfo.Document?.Definitions
            .OfType<OperationDefinitionNode>()
            .Any(definition => definition.Operation == OperationType.Mutation
                && (string.IsNullOrEmpty(operationName) || definition.Name?.Value == operationName)) == true;
    }
}
