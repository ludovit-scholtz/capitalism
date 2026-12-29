using System.Text.Json;
using Api.Data;
using Api.Data.Entities;
using Api.Utilities;
using HotChocolate;
using HotChocolate.Language;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Api.Security;

/// <summary>
/// Deny-by-default enforcement gate for API-key-authenticated GraphQL operations.
/// </summary>
public sealed partial class ApiKeyScopeMiddleware(RequestDelegate next)
{
    private readonly ILogger<ApiKeyScopeMiddleware> _logger = NullLogger<ApiKeyScopeMiddleware>.Instance;

    private sealed record MutationRule(
        string? RequiredPrimaryScope,
        bool RequiresCompanyBinding,
        Func<JsonElement, AppDbContext, Guid, CancellationToken, ValueTask<IReadOnlyCollection<Guid>>>? CompanyResolver = null);

    private sealed record RequestDescriptor(
        string OperationName,
        string OperationType,
        string ScopeUsed);

    private sealed record ScopeDecision(
        bool IsAllowed,
        string OperationName,
        string OperationType,
        string ScopeUsed,
        string? DenialCode,
        string? DenialReason = null,
        string? AttemptedObjectId = null);

    private static readonly IReadOnlyDictionary<string, MutationRule> MutationRules =
        new Dictionary<string, MutationRule>(StringComparer.Ordinal)
        {
            // Trading-only operations.
            ["executeForexSwap"] = new(ApiKeyScopes.TradingOnly, true, ResolveForexCompanyIdsAsync),
            ["buyShares"] = new(ApiKeyScopes.TradingOnly, true, ResolveTradingAccountCompanyIdsAsync),
            ["sellShares"] = new(ApiKeyScopes.TradingOnly, true, ResolveTradingAccountCompanyIdsAsync),
            ["replaceCEO"] = new(ApiKeyScopes.TradingOnly, true, ResolveDirectCompanyIdsAsync),
            ["placeLimitOrder"] = new(ApiKeyScopes.TradingOnly, true, ResolveActiveTradingCompanyIdsAsync),
            ["cancelLimitOrder"] = new(ApiKeyScopes.TradingOnly, true, ResolveLimitOrderOwnerCompanyIdsAsync),
            // A rule that binds but names no resolver spends the person's own money or makes something no listed company owns:
            // a company-bound key may not run it.
            ["createGoldAmmPool"] = new(ApiKeyScopes.TradingOnly, true),
            ["addGoldAmmLiquidity"] = new(ApiKeyScopes.TradingOnly, true),
            ["removeGoldAmmLiquidity"] = new(ApiKeyScopes.TradingOnly, true),
            ["executeGoldAmmSwap"] = new(ApiKeyScopes.TradingOnly, true),
            ["proposeDividend"] = new(ApiKeyScopes.TradingOnly, true, ResolveDividendCompanyIdsAsync),
            ["voteDividend"] = new(ApiKeyScopes.TradingOnly, true), // votes the person's own shares
            ["voteDividendProposal"] = new(ApiKeyScopes.TradingOnly, true, ResolveDividendCompanyIdsAsync),

            // Bot-only automation / company management operations.
            ["createCompany"] = new(ApiKeyScopes.BotOnly, true),
            ["updateCompanySettings"] = new(ApiKeyScopes.BotOnly, true, ResolveDirectCompanyIdsAsync),
            ["switchAccountContext"] = new(ApiKeyScopes.BotOnly, true, ResolveSwitchContextCompanyIdsAsync),
            ["storeBuildingConfiguration"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingCompanyIdsAsync),
            ["cancelBuildingConfiguration"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingCompanyIdsAsync),
            ["buyFromExchange"] = new(ApiKeyScopes.BotOnly, true, ResolveExchangeBuyCompanyIdsAsync),
            ["sellToExchange"] = new(ApiKeyScopes.BotOnly, true, ResolveExchangeSellCompanyIdsAsync),
            ["acceptLoan"] = new(ApiKeyScopes.BotOnly, true, ResolveAcceptLoanCompanyIdsAsync),
            ["repayLoanDebt"] = new(ApiKeyScopes.BotOnly, true, ResolveLoanBorrowerCompanyIdsAsync),
            ["setBuildingForSale"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingCompanyIdsAsync),
            ["makeOfferOnBuilding"] = new(ApiKeyScopes.BotOnly, true, ResolveMakeOfferBuyerCompanyIdsAsync),
            ["acceptBuildingOffer"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingOfferSellerCompanyIdsAsync),
            ["cancelBuildingOffer"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingOfferSellerCompanyIdsAsync),
            ["destroyBuilding"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingCompanyIdsAsync),
            ["setRentPerSqm"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingCompanyIdsAsync),
            ["fundBuildingBankAccount"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingCompanyIdsAsync),
            ["assignBuildingBankAccount"] = new(ApiKeyScopes.BotOnly, true, ResolveBuildingCompanyIdsAsync),
            ["createCompanyBankAccount"] = new(ApiKeyScopes.BotOnly, true, ResolveDirectCompanyIdsAsync),
            ["closeCompanyBankAccount"] = new(ApiKeyScopes.BotOnly, true, ResolveBankAccountCompanyIdsAsync),
            ["transferFunds"] = new(ApiKeyScopes.BotOnly, true, ResolveTransferFundsCompanyIdsAsync),
            ["openBankAccount"] = new(ApiKeyScopes.BotOnly, true, ResolveDepositorCompanyIdsAsync),
            ["closeBankAccount"] = new(ApiKeyScopes.BotOnly, true, ResolveDepositCompanyIdsAsync),
            ["unlockCity"] = new(ApiKeyScopes.BotOnly, true),
            ["createPersonalBankAccount"] = new(ApiKeyScopes.BotOnly, true),

            // Explicit deny-by-default gates for privileged or dangerous operations.
            ["placeBuilding"] = new(null, true),
            ["purchaseLot"] = new(null, true),
            ["setPlayerInvisibleInChat"] = new(null, false),
            ["setLocalGameAdminRole"] = new(null, false),
            ["assignGlobalGameAdminRole"] = new(null, false),
            ["removeGlobalGameAdminRole"] = new(null, false),
            ["updateRealWorldBillionaire"] = new(null, false),
            ["upsertGameNewsEntry"] = new(null, false),
            ["markGameNewsRead"] = new(null, false),
            ["markAllGameNewsRead"] = new(null, false),
            ["generateApiKey"] = new(null, false),
            ["revokeApiKey"] = new(null, false),
            ["forceRevokeApiKey"] = new(null, false),
            ["revokeAllPlayerApiKeys"] = new(null, false),
        };

    public ApiKeyScopeMiddleware(RequestDelegate next, ILogger<ApiKeyScopeMiddleware> logger) : this(next)
    {
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, AppDbContext db, BotOwnershipGuard ownershipGuard)
    {
        if (!ShouldInspect(context)
            || context.Items[ApiKeyRequestContext.HttpContextItemKey] is not ApiKeyRequestContext apiKeyContext)
        {
            await next(context);
            return;
        }

        var normalizedScopes = apiKeyContext.Scopes
            .Select(ApiKeyScopes.Normalize)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        context.Request.EnableBuffering();
        string requestBody;
        using (var reader = new StreamReader(context.Request.Body, leaveOpen: true))
        {
            requestBody = await reader.ReadToEndAsync(context.RequestAborted);
        }
        context.Request.Body.Position = 0;

        var scopeDecisions = await EvaluateRequestAsync(
            requestBody,
            normalizedScopes,
            apiKeyContext,
            db,
            ownershipGuard,
            context.RequestAborted);

        var deniedDecision = scopeDecisions.FirstOrDefault(decision => !decision.IsAllowed);
        if (deniedDecision is not null)
        {
            await PersistAuditLogsAsync(context, db, apiKeyContext, [deniedDecision], context.RequestAborted);
            await WriteForbiddenAsync(
                context,
                deniedDecision.DenialCode ?? "API_KEY_SCOPE_FORBIDDEN",
                deniedDecision.DenialReason == ArgumentShapeReason
                    ? "Forbidden. A company-bound key passes every argument as a variable with the argument's name."
                    : "Forbidden.");
            return;
        }

        await next(context);

        // A resolver that failed may have left changes tracked; saving the audit rows must not save those with them.
        db.ChangeTracker.Clear();
        await PersistAuditLogsAsync(context, db, apiKeyContext, scopeDecisions, context.RequestAborted);
    }

    private static bool ShouldInspect(HttpContext context)
        => HttpMethods.IsPost(context.Request.Method)
            && context.Request.Path.StartsWithSegments("/graphql", StringComparison.OrdinalIgnoreCase);

    private async Task<List<ScopeDecision>> EvaluateRequestAsync(
        string requestBody,
        IReadOnlyCollection<string> normalizedScopes,
        ApiKeyRequestContext apiKeyContext,
        AppDbContext db,
        BotOwnershipGuard ownershipGuard,
        CancellationToken cancellationToken)
    {
        var results = new List<ScopeDecision>();
        if (string.IsNullOrWhiteSpace(requestBody))
        {
            return [Unreadable()];
        }

        try
        {
            using var document = JsonDocument.Parse(requestBody);
            if (HasRepeatedKeys(document.RootElement))
            {
                return [Unreadable()];
            }

            if (document.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in document.RootElement.EnumerateArray())
                {
                    var decision = await EvaluateSingleRequestAsync(entry, normalizedScopes, apiKeyContext, db, ownershipGuard, cancellationToken);
                    results.AddRange(decision is { Count: > 0 } ? decision : [Unreadable()]);
                }

                return results.Count > 0 ? results : [Unreadable()];
            }

            var singleResult = await EvaluateSingleRequestAsync(document.RootElement, normalizedScopes, apiKeyContext, db, ownershipGuard, cancellationToken);
            if (singleResult is not null)
            {
                results.AddRange(singleResult);
            }
        }
        // Only an unreadable request is a refusal. A fault of the server stays a server error, which a client retries.
        catch (Exception ex) when (ex is JsonException or SyntaxException)
        {
            _logger.LogDebug(ex, "Unable to parse GraphQL request payload while checking API key scopes.");
            return [Unreadable()];
        }

        return results.Count > 0 ? results : [Unreadable()];
    }

    private async Task<List<ScopeDecision>?> EvaluateSingleRequestAsync(
        JsonElement requestRoot,
        IReadOnlyCollection<string> normalizedScopes,
        ApiKeyRequestContext apiKeyContext,
        AppDbContext db,
        BotOwnershipGuard ownershipGuard,
        CancellationToken cancellationToken)
    {
        if (!HasOnlyKnownMembers(requestRoot)
            || !requestRoot.TryGetProperty("query", out var queryElement)
            || queryElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var query = queryElement.GetString();
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        if (normalizedScopes.Count == 0)
        {
            var deniedDescriptor = await DescribeOperationAsync(requestRoot, query, cancellationToken);
            return
            [
                new ScopeDecision(
                    false,
                    deniedDescriptor.OperationName,
                    deniedDescriptor.OperationType,
                    "none",
                    "API_KEY_SCOPE_FORBIDDEN")
            ];
        }

        var variables = requestRoot.TryGetProperty("variables", out var variablesElement) && variablesElement.ValueKind == JsonValueKind.Object
            ? variablesElement
            : default;

        var graphqlDocument = Utf8GraphQLParser.Parse(query);
        var operation = ResolveOperation(graphqlDocument, requestRoot);
        if (operation is null)
        {
            return null;
        }

        var fields = GraphQlRootFields.Of(graphqlDocument, operation);
        var rootFields = fields
            .Select(field => field.Name.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (operation.Operation == OperationType.Query)
        {
            return
            [
                new ScopeDecision(
                    true,
                    string.Join(", ", rootFields),
                    "query",
                    normalizedScopes.Contains(ApiKeyScopes.ReadOnly, StringComparer.Ordinal)
                        ? ApiKeyScopes.ReadOnly
                        : normalizedScopes.First(),
                    null)
            ];
        }

        var decisions = new List<ScopeDecision>();
        foreach (var rootField in rootFields)
        {
            if (!MutationRules.TryGetValue(rootField, out var rule)
                || string.IsNullOrWhiteSpace(rule.RequiredPrimaryScope)
                || !normalizedScopes.Contains(rule.RequiredPrimaryScope, StringComparer.Ordinal))
            {
                decisions.Add(new ScopeDecision(
                    false,
                    rootField,
                    "mutation",
                    rule?.RequiredPrimaryScope ?? "none",
                    "API_KEY_SCOPE_FORBIDDEN"));
                continue;
            }

            var scopeUsed = rule.RequiredPrimaryScope;
            if (rule.RequiresCompanyBinding
                && normalizedScopes.Contains(ApiKeyScopes.CompanyBound, StringComparer.Ordinal))
            {
                var bound = fields.Where(field => field.Name.Value == rootField).ToList();
                // A mutation with no resolver is closed to bound keys however it is written, so no advice on its shape.
                if (rule.CompanyResolver is not null && !ArgumentsAreTheCheckedVariables(bound, variables))
                {
                    decisions.Add(new ScopeDecision(
                        false, rootField, "mutation", ApiKeyScopes.CompanyBound, "API_KEY_SCOPE_FORBIDDEN", ArgumentShapeReason));
                    continue;
                }

                var companyIds = rule.CompanyResolver is null
                    ? []
                    : await rule.CompanyResolver(OnlyArguments(bound, variables), db, apiKeyContext.PlayerId, cancellationToken);

                if (companyIds.Count == 0
                    || companyIds.Any(companyId => !apiKeyContext.CompanyIds.Contains(companyId)))
                {
                    decisions.Add(new ScopeDecision(
                        false,
                        rootField,
                        "mutation",
                        ApiKeyScopes.CompanyBound,
                        "API_KEY_SCOPE_FORBIDDEN"));
                    continue;
                }

                scopeUsed = $"{rule.RequiredPrimaryScope},{ApiKeyScopes.CompanyBound}";
            }

            try
            {
                await ownershipGuard.EnsureMutationOwnershipAsync(rootField, variables, apiKeyContext.PlayerId, cancellationToken);
            }
            catch (GraphQLException ex) when (TryGetErrorCode(ex) == BotOwnershipGuard.NotFoundOrNotOwnedCode)
            {
                var denialReason = TryGetErrorExtension(ex, "authorizationReason");
                var attemptedObjectId = TryGetErrorExtension(ex, "attemptedObjectId");
                decisions.Add(new ScopeDecision(
                    false,
                    rootField,
                    "mutation",
                    scopeUsed,
                    BotOwnershipGuard.NotFoundOrNotOwnedCode,
                    denialReason,
                    attemptedObjectId));
                continue;
            }

            decisions.Add(new ScopeDecision(true, rootField, "mutation", scopeUsed, null));
        }

        return decisions;
    }

    private static OperationDefinitionNode? ResolveOperation(DocumentNode document, JsonElement requestRoot)
    {
        var requestedOperationName = requestRoot.TryGetProperty("operationName", out var operationNameElement)
            && operationNameElement.ValueKind == JsonValueKind.String
            ? operationNameElement.GetString()
            : null;

        var operations = document.Definitions.OfType<OperationDefinitionNode>().ToList();
        if (!string.IsNullOrWhiteSpace(requestedOperationName))
        {
            return operations.FirstOrDefault(operation =>
                string.Equals(operation.Name?.Value, requestedOperationName, StringComparison.Ordinal));
        }

        return operations.FirstOrDefault();
    }

    private async Task<RequestDescriptor> DescribeOperationAsync(
        JsonElement requestRoot,
        string query,
        CancellationToken cancellationToken)
    {
        try
        {
            var document = Utf8GraphQLParser.Parse(query);
            var operation = ResolveOperation(document, requestRoot);
            if (operation is null)
            {
                return new RequestDescriptor("unknown", "unknown", "none");
            }

            var rootFields = GraphQlRootFields.Of(document, operation)
                .Select(field => field.Name.Value)
                .Distinct(StringComparer.Ordinal);
            return new RequestDescriptor(
                string.Join(", ", rootFields),
                operation.Operation == OperationType.Query ? "query" : "mutation",
                "none");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Unable to describe GraphQL request while checking API key scopes.");
            return new RequestDescriptor("unknown", "unknown", "none");
        }
    }

    private static async Task PersistAuditLogsAsync(
        HttpContext context,
        AppDbContext db,
        ApiKeyRequestContext apiKeyContext,
        IReadOnlyCollection<ScopeDecision> decisions,
        CancellationToken cancellationToken)
    {
        if (decisions.Count == 0)
        {
            return;
        }

        var ipAddress = context.Connection.RemoteIpAddress?.ToString();
        foreach (var decision in decisions)
        {
            db.PlayerApiKeyAuditLogs.Add(new Data.Entities.PlayerApiKeyAuditLog
            {
                Id = Guid.NewGuid(),
                PlayerApiKeyId = apiKeyContext.KeyId,
                PlayerId = apiKeyContext.PlayerId,
                // The column holds 160 characters; the name is chosen by the caller and may join many fields.
                OperationName = decision.OperationName.Length > 160 ? decision.OperationName[..160] : decision.OperationName,
                OperationType = decision.OperationType,
                ScopeUsed = decision.ScopeUsed,
                WasAllowed = decision.IsAllowed,
                DenialCode = decision.DenialCode,
                DenialReason = decision.DenialReason,
                AttemptedObjectId = decision.AttemptedObjectId,
                IpAddress = ipAddress,
                SessionContext = context.TraceIdentifier,
                OccurredAtUtc = DateTime.UtcNow,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task WriteForbiddenAsync(HttpContext context, string code, string message)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json";
        await JsonSerializer.SerializeAsync(
            context.Response.Body,
            new
            {
                data = (object?)null,
                errors = new[]
                {
                    new
                    {
                        message,
                        extensions = new { code }
                    }
                }
            },
            cancellationToken: context.RequestAborted);
    }

    private static string? TryGetErrorCode(GraphQLException ex)
        => ex.Errors.FirstOrDefault()?.Code;

    private static string? TryGetErrorExtension(GraphQLException ex, string key)
    {
        var error = ex.Errors.FirstOrDefault();
        if (error?.Extensions is null)
        {
            return null;
        }

        if (!error.Extensions.TryGetValue(key, out var value) || value is null)
        {
            return null;
        }

        return value.ToString();
    }
}
