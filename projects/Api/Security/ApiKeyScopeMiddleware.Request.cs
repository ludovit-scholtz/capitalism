using System.Text.Json;
using HotChocolate.Language;

namespace Api.Security;

// What a request is allowed to look like. A request that cannot be read in full is refused, never let through unchecked.
public sealed partial class ApiKeyScopeMiddleware
{
    private static ScopeDecision Unreadable() => new(false, "unknown", "unknown", "none", "API_KEY_SCOPE_FORBIDDEN");

    /// <summary>A repeated JSON key could be read one way here and another way by the GraphQL server.</summary>
    private static bool HasRepeatedKeys(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                return element.EnumerateObject().Any(property => !names.Add(property.Name) || HasRepeatedKeys(property.Value));
            case JsonValueKind.Array:
                return element.EnumerateArray().Any(HasRepeatedKeys);
            default:
                return false;
        }
    }

    /// <summary>
    /// The company binding is checked against the request's variables, so every argument must be a variable of the argument's
    /// own name that the request supplies: no literals, renamed variables or defaults that would be used instead.
    /// </summary>
    private static bool ArgumentsAreTheCheckedVariables(IEnumerable<FieldNode> fields, JsonElement variables) =>
        fields.SelectMany(field => field.Arguments).All(argument =>
            argument.Value is VariableNode variable
            && variable.Name.Value == argument.Name.Value
            && variables.ValueKind == JsonValueKind.Object
            && variables.TryGetProperty(variable.Name.Value, out _));
}
