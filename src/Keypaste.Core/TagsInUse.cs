namespace Keypaste.Core;

/// <summary>The tags a vault's items carry, which a tag picker offers.</summary>
public static class TagsInUse
{
    /// <summary>
    /// Every tag an item outside keypaste's own groups and the recycle bin carries, each once, ordinally; a malformed project tag is left out, since
    /// it puts an item in no project and Security reports it, so offering it would spread the mistake.
    /// </summary>
    /// <param name="vault">The vault.</param>
    /// <returns>The tags; two that differ only in case are both listed, as KeePass keeps them apart.</returns>
    public static IReadOnlyList<string> Of(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return
        [
            .. vault.ReadTags()
                .Where(entry => !ReservedGroups.IsReserved(entry.Name.GroupPath))
                .SelectMany(entry => entry.Tags)
                .Where(tag => ProjectTag.Read(tag).Kind != ProjectTagKind.Malformed)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }
}
