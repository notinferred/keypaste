namespace Keypaste.Core.Upgrades;

/// <summary>The keys of <c>app.toml</c> an earlier keypaste wrote and this one drops on its next save of the file; nothing else reads them.</summary>
internal static class AppSettingsUpgrade
{
    /// <summary>Where a keypaste before the search bar kept the choice between quick search and the window, in the shortcut section.</summary>
    internal const string SearchOpensKey = "opens";

    /// <summary>The section where a keypaste before memory-only recent searches kept them, item names in plain text.</summary>
    internal const string SearchSectionName = "search";
}
