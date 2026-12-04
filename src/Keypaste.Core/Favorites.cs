namespace Keypaste.Core;

/// <summary>The tag that makes an item a favorite, kept in the vault so it syncs and KeePassXC shows it.</summary>
public static class Favorites
{
    /// <summary>The tag keypaste writes, in lower case as the app's Favorite button has always written it.</summary>
    public const string Tag = "favorite";

    /// <summary>Whether a tag marks a favorite, in any case, since other apps and keypaste's importers before 2026-12 wrote <c>Favorite</c>.</summary>
    /// <param name="tag">The tag.</param>
    /// <returns><see langword="true"/> for <see cref="Tag"/> in any case.</returns>
    public static bool IsFavoriteTag(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);

        return string.Equals(tag, Tag, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether an item's tags make it a favorite.</summary>
    /// <param name="tags">The item's own tags.</param>
    /// <returns><see langword="true"/> when one of them is <see cref="Tag"/> in any case.</returns>
    public static bool AreFavorite(IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);

        return tags.Any(IsFavoriteTag);
    }
}
