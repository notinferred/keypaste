namespace Keypaste.Core.Upgrades;

/// <summary>The keys of <c>app.toml</c> an earlier keypaste wrote and this one drops on its next save of the file; nothing else reads them.</summary>
internal static class AppSettingsUpgrade
{
    /// <summary>Where a keypaste before the search bar kept the choice between quick search and the window, in the shortcut section.</summary>
    internal const string SearchOpensKey = "opens";

    /// <summary>The section where a keypaste before memory-only recent searches kept them, item names in plain text.</summary>
    internal const string SearchSectionName = "search";

    /// <summary>The sections where a keypaste whose New menu offered the kinds made last kept them, one for each vault.</summary>
    internal const string KindsUsedSectionName = "new_item";

    /// <summary>Where a keypaste that could minimize its window into the tray kept that choice, in the tray section.</summary>
    internal const string MinimizeKey = "minimize";

    /// <summary>Where a keypaste that could lock as its window was minimized kept that choice; the locks on sleep and with the screen took its place.</summary>
    internal const string LockWhenMinimizedKey = "lock_when_minimized";

    /// <summary>The section where a keypaste that told once how long Always allow now lasts kept that it had.</summary>
    internal const string AgentsSectionName = "agents";

    /// <summary>Where, in <see cref="AgentsSectionName"/>, it kept that.</summary>
    internal const string LastsNoticeKey = "lasts_notice";

    /// <summary>
    /// The window's table sorts as this keypaste reads them: Items' list sorted by Last used, the Recent sort since 1.1, keeps its way
    /// as Recent; one sorted by a column the list no longer offers (Username, URL) goes back to the list's own order, Recent.
    /// </summary>
    /// <param name="sorts">What an earlier keypaste wrote, <c>table:column:direction</c> joined by commas, or null.</param>
    /// <returns>The sorts with Items' converted, or null when none are left.</returns>
    internal static string? TableSorts(string? sorts)
    {
        if (sorts is null)
        {
            return null;
        }

        var kept = sorts.Split(',').Select(sort => sort.Split(':') switch
        {
            ["items", "last-used", var direction] => $"items:recent:{direction}",
            ["items", "username" or "url", _] => null,
            _ => sort,
        }).OfType<string>().ToList();
        return kept.Count == 0 ? null : string.Join(',', kept);
    }
}
