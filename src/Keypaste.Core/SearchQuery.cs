namespace Keypaste.Core;

/// <summary>
/// How a search's text reads: <c>tag:</c> and a name asks for that whole tag, in any case; anything else is found in an item's
/// title, folder, username, website or one of its tags. Only names are read, never a value.
/// </summary>
public static class SearchQuery
{
    /// <summary>What starts a query asking for one whole tag.</summary>
    public const string TagPrefix = "tag:";

    /// <summary>The tag a query asks for, or null when it asks for text.</summary>
    /// <param name="query">The query as typed.</param>
    /// <returns>The tag, trimmed and possibly empty, or null.</returns>
    public static string? TagOf(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var trimmed = query.Trim();
        return trimmed.StartsWith(TagPrefix, StringComparison.OrdinalIgnoreCase) ? trimmed[TagPrefix.Length..].Trim() : null;
    }

    /// <summary>Whether a query finds an item by its names, as <see cref="Vault.Search"/> finds it.</summary>
    /// <param name="query">The query as typed.</param>
    /// <param name="item">The item, as a smart group's conditions read it.</param>
    /// <returns><see langword="true"/> when the query is not blank and finds it.</returns>
    public static bool Finds(string query, SmartItem item)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(item);

        if (TagOf(query) is { } tag)
        {
            return tag.Length > 0 && item.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase);
        }

        var text = query.Trim();

        return text.Length > 0
            && new[] { item.Name.Title, item.Name.GroupPath, item.Username, item.Url }.Concat(item.Tags).Any(name => name.Contains(text, StringComparison.OrdinalIgnoreCase));
    }
}
