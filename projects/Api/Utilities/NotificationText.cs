using Api.Data.Entities;

namespace Api.Utilities;

/// <summary>
/// The wording of a notification. Clients translate it by <paramref name="Key"/>, filling in <paramref name="Args"/>;
/// the English title and message are stored for clients that cannot. Numbers go in as numbers, already rounded, so
/// that the client formats them for its language.
/// </summary>
public sealed record NotificationText(string Key, string Title, string Message, object? Args = null);

/// <summary>Arguments of a <see cref="NotificationText"/> that the client translates as well.</summary>
public static class NotificationArgs
{
    /// <summary>An amount of money, which is always shown with its cents.</summary>
    public static object Money(decimal amount, int decimals = 2) =>
        new { money = decimal.Round(amount, decimals, MidpointRounding.AwayFromZero) };

    /// <summary>A text of its own, under the same translation section as the notification keys.</summary>
    public static object Text(string key) => new { key };

    /// <summary>A resource or product by its catalog slug, or the plain name when it is in neither list.</summary>
    public static object Item(
        IReadOnlyDictionary<Guid, ResourceType> resources,
        IReadOnlyDictionary<Guid, ProductType> products,
        Guid? resourceId,
        Guid? productId,
        string fallbackName)
    {
        if (resourceId is Guid resource && resources.TryGetValue(resource, out var resourceType))
        {
            return new { resource = resourceType.Slug, name = resourceType.Name };
        }

        return productId is Guid product && products.TryGetValue(product, out var productType)
            ? new { product = productType.Slug, name = productType.Name }
            : fallbackName;
    }
}
