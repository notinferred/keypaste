using Keypaste.Core;

namespace Keypaste.Desktop.Presentation;

/// <summary>
/// What an item with no title shows in its title's place, in the list and the item's header: its site without the scheme, else its
/// username. The item stays unnamed, its title empty, until the person names it.
/// </summary>
internal static class UnnamedItem
{
    /// <summary>Whether a title draws as nothing, so the item is unnamed.</summary>
    internal static bool IsUnnamed(string title) => EntryNameSanitizer.Sanitize(title).Text == EntryNameSanitizer.Placeholder && !string.Equals(title, EntryNameSanitizer.Placeholder, StringComparison.Ordinal);

    /// <summary>
    /// The title as the list and the header draw it: the title, or for an unnamed item its site's host, else its username, each scrubbed as a
    /// title is; the placeholder when it has neither.
    /// </summary>
    internal static string Shown(string title, string url, string username)
    {
        if (!IsUnnamed(title))
        {
            return EntryNameSanitizer.Sanitize(title).Text;
        }

        var site = WebAddress.TryOpenable(url, out var address) && address.Host.Length > 0 ? address.Host : WithoutScheme(url);
        return EntryNameSanitizer.Sanitize(site.Length > 0 ? site : username).Text;
    }

    // An address no browser opens, said without its scheme and trailing slash, "intranet/wiki" for "smb://intranet/wiki/".
    private static string WithoutScheme(string url)
    {
        var at = url.IndexOf("://", StringComparison.Ordinal);
        return (at >= 0 ? url[(at + 3)..] : url).Trim().TrimEnd('/');
    }
}
