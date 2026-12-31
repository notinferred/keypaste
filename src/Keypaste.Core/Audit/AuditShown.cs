namespace Keypaste.Core.Audit;

/// <summary>Which items a listing or a search showed an agent, each by its ID and never by its name or a value.</summary>
/// <remarks>Being shown an item is not a use of it, so nothing that says when an item was last used reads this.</remarks>
/// <param name="Count">How many items were shown.</param>
public sealed record AuditShown(int Count)
{
    /// <summary>The fewest items a list repeated the same day is named rather than written again.</summary>
    /// <remarks>More than one search can show with its links, so only a listing's line ever names another's list.</remarks>
    internal const int LongList = 250;

    /// <summary>Each item's UUID as hex, the ones found before the ones only linked to them; empty when the writer was not told them.</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>The ID of an earlier request of the same day whose line holds this same list, or null when this line holds its own.</summary>
    public string? SameAs { get; init; }

    /// <summary>What a listing showed.</summary>
    /// <param name="names">Each item listed.</param>
    /// <returns>The items by ID.</returns>
    internal static AuditShown Of(IReadOnlyList<ListedEntry> names) => new(names.Count) { Items = IdsOf(names.Select(entry => entry.Item)) };

    /// <summary>What a search showed: the items found, then the ones it named only as linked to them.</summary>
    /// <param name="found">Each item found.</param>
    /// <param name="linked">Each item a link names, found or not.</param>
    /// <returns>The items by ID, each once, counted by name where they carry none.</returns>
    internal static AuditShown Of(IReadOnlyList<EntryName> found, IReadOnlyList<EntryName> linked)
    {
        List<EntryName> all = [.. found, .. linked];
        var ids = IdsOf(all.Select(name => name.Uuid));

        return new AuditShown(all.All(name => name.Uuid is not null) ? ids.Count : found.Count + linked.Except(found).Count()) { Items = ids };
    }

    /// <summary>What tells one vault's long list from another.</summary>
    internal string Fingerprint(string? vault, string? vaultId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{vault}\n{vaultId}\n{string.Join('\n', Items)}")));

    /// <summary>Whether a text is an item's UUID as hex, the only thing a line's list may hold.</summary>
    internal static bool IsItem(string text) => text.Length == 32 && text.All(char.IsAsciiHexDigit);

    private static List<string> IdsOf(IEnumerable<string?> items) =>
        [.. items.OfType<string>().Distinct(StringComparer.Ordinal)];
}
