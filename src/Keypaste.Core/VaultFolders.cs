namespace Keypaste.Core;

/// <summary>One of a vault's groups as a folder: one level deep, a nested group named by its whole path.</summary>
/// <param name="GroupPath">The group's path as the file holds it, such as <c>Work/AWS</c>.</param>
/// <param name="Name">What it is called on screen, such as <c>Work / AWS</c>, scrubbed as a name is.</param>
/// <param name="Count">How many items the group holds itself, not counting the folders under it.</param>
public sealed record VaultFolder(string GroupPath, string Name, int Count);

/// <summary>
/// A vault's groups as the app shows them: folders one level deep, a nested group flattened to one folder named by its
/// path, never restructured. keypaste's own groups and the projects' <c>env</c> groups are not folders.
/// </summary>
public static class VaultFolders
{
    /// <summary>What joins a nested group's names in its folder's name.</summary>
    public const string Separator = " / ";

    /// <summary>Whether a group shows as a folder: any group but keypaste's own and the projects' <c>env</c> group and those under it.</summary>
    /// <param name="groupPath">A group path as <see cref="VaultEntry.GroupPath"/> spells it.</param>
    /// <returns><see langword="true"/> for a folder; <see langword="false"/> for the root and the groups above.</returns>
    public static bool IsFolder(string groupPath)
    {
        ArgumentNullException.ThrowIfNull(groupPath);

        return groupPath.Length > 0
            && !ReservedGroups.IsReserved(groupPath)
            && !string.Equals(groupPath, EnvConvention.RootGroup, StringComparison.Ordinal)
            && !groupPath.StartsWith(EnvConvention.RootGroup + "/", StringComparison.Ordinal);
    }

    /// <summary>A folder's name: the group's names joined with <see cref="Separator"/>, each scrubbed as an item's name is.</summary>
    /// <param name="groupPath">A group path as <see cref="VaultEntry.GroupPath"/> spells it.</param>
    /// <returns>The name, or empty for the root.</returns>
    public static string NameOf(string groupPath)
    {
        ArgumentNullException.ThrowIfNull(groupPath);

        return groupPath.Length == 0
            ? string.Empty
            : string.Join(Separator, groupPath.Split('/').Select(part => EntryNameSanitizer.Sanitize(part).Text));
    }

    /// <summary>Whether a folder holds a group: the folder itself or any folder inside it, so <c>Work</c> holds <c>Work/AWS</c> but not <c>Workshop</c>.</summary>
    /// <param name="folder">The folder's group path, such as <c>Work</c>.</param>
    /// <param name="groupPath">An item's group path as <see cref="VaultEntry.GroupPath"/> spells it.</param>
    /// <param name="comparison">How the names compare.</param>
    /// <returns><see langword="true"/> when the group is the folder or under it.</returns>
    public static bool Holds(string folder, string groupPath, StringComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(folder);
        ArgumentNullException.ThrowIfNull(groupPath);

        return folder.Length > 0
            && groupPath.StartsWith(folder, comparison)
            && (groupPath.Length == folder.Length || groupPath[folder.Length] == '/');
    }

    /// <summary>The group's own name, the last of its path, which a rename replaces.</summary>
    /// <param name="groupPath">A group path as <see cref="VaultEntry.GroupPath"/> spells it.</param>
    /// <returns>The last name, unscrubbed.</returns>
    public static string LeafOf(string groupPath)
    {
        ArgumentNullException.ThrowIfNull(groupPath);

        return groupPath[(groupPath.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
    }

    /// <summary>Every folder of an open vault in path order, empty ones included, with how many items each holds itself.</summary>
    /// <param name="vault">The vault.</param>
    /// <returns>The folders; none for a vault holding only the root.</returns>
    public static IReadOnlyList<VaultFolder> Read(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var counts = vault.ReadEntries()
            .GroupBy(entry => entry.GroupPath, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        return
        [
            .. vault.ReadGroupPaths()
                .Where(IsFolder)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(path => new VaultFolder(path, NameOf(path), counts.GetValueOrDefault(path))),
        ];
    }

    /// <summary>The folders a deletion of <paramref name="groupPath"/> takes with it: the group and every folder under it.</summary>
    /// <param name="folders">The vault's folders, as <see cref="Read"/> lists them.</param>
    /// <param name="groupPath">The folder to delete.</param>
    /// <returns>It and those under it, in path order.</returns>
    public static IReadOnlyList<VaultFolder> Beneath(IReadOnlyList<VaultFolder> folders, string groupPath)
    {
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(groupPath);

        return
        [
            .. folders.Where(folder => string.Equals(folder.GroupPath, groupPath, StringComparison.Ordinal)
                || folder.GroupPath.StartsWith(groupPath + "/", StringComparison.Ordinal)),
        ];
    }
}
