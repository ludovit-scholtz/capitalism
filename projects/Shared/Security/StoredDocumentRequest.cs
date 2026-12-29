using System.Text.Json;

namespace Capitalism.Shared.Security;

/// <summary>
/// The GraphQL server runs a stored document named by id in place of the query beside it, which every HTTP guard reads.
/// Stored operations are not used, so such a request is refused.
/// </summary>
public static class StoredDocumentRequest
{
    /// <summary>True when the request body, or any entry of a batch, names a document by id or persisted-query hash.</summary>
    public static bool IsNamedIn(string requestBody)
    {
        using var document = JsonDocument.Parse(requestBody);
        var items = document.RootElement.ValueKind == JsonValueKind.Array
            ? document.RootElement.EnumerateArray().ToList()
            : [document.RootElement];
        return items.Any(item => item.ValueKind == JsonValueKind.Object && item.EnumerateObject().Any(Names));
    }

    /// <summary>True when the member of a request names a stored document.</summary>
    public static bool Names(JsonProperty member) =>
        (member.Name is "id" or "documentId" && member.Value.ValueKind != JsonValueKind.Null)
        || (member.Name == "extensions"
            && member.Value.ValueKind == JsonValueKind.Object
            && member.Value.TryGetProperty("persistedQuery", out _));
}
