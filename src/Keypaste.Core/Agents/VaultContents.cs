namespace Keypaste.Core.Agents;

/// <summary>What the open vault holds that a sentence about access can name, by name and never by value.</summary>
/// <param name="Places">The environments, project by project.</param>
/// <param name="Folders">The folders, by path.</param>
/// <param name="Items">The items, by title.</param>
/// <param name="KeysNotSecret">How many keys are marked not secret, each counted once in a project.</param>
public sealed record VaultContents(IReadOnlyList<AskedPlace> Places, IReadOnlyList<ContentFolder> Folders, IReadOnlyList<ContentItem> Items, int KeysNotSecret)
{
    /// <summary>What a vault that isn't open holds.</summary>
    public static VaultContents None { get; } = new([], [], [], 0);

    /// <summary>Reads them.</summary>
    /// <param name="vault">The open vault.</param>
    /// <returns>What it holds.</returns>
    public static VaultContents Read(Vault vault)
    {
        ArgumentNullException.ThrowIfNull(vault);
        var (_, items, folders, memberships) = vault.ReadAccessPlaces();
        List<AskedPlace> places =
        [
            .. (from project in memberships.Places.Projects
                where project.IsLive
                from stage in project.Stages
                where stage.IsLive
                select new AskedPlace(project.Names[0], stage.Names[0], project.Id, stage.Id))
                .OrderBy(place => place.Project, StringComparer.CurrentCultureIgnoreCase).ThenBy(place => place.Environment, StringComparer.CurrentCultureIgnoreCase),
        ];

        return new VaultContents(
            places,
            [.. folders.Select(folder => new ContentFolder(folder.Key, folder.Value.Name, folder.Value.Within)).OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)],
            [
                .. items.Where(item => item.Name is { } name && !ReservedGroups.IsReserved(name.GroupPath))
                    .OrderBy(item => item.Name!.Title, StringComparer.CurrentCultureIgnoreCase)
                    .Select(item => new ContentItem(item.Id, item.Name!, item.Kind, item.Folders)
                    {
                        Projects = [.. places.Where(place => place.Tags.Any(tag => item.Tags.Contains(tag, StringComparer.Ordinal))).Select(place => place.ProjectId).Distinct(StringComparer.Ordinal)],
                    }),
            ],
            (from item in items
             where item.Name is not null
             from subject in item.Subjects
             where !subject.IsAttachment && vault.ShowsAsNotSecret(item.Name!, subject.Name)
             from project in item.Tags.SelectMany(tag => ProjectTag.ProjectsOf([tag])).Distinct(StringComparer.Ordinal)
             select (project, subject.Name)).Distinct().Count());
    }
}

/// <summary>A folder.</summary>
/// <param name="Id">Its UUID as hex.</param>
/// <param name="Name">Its path.</param>
/// <param name="Within">The UUIDs of the folders it is in, the innermost first.</param>
public sealed record ContentFolder(string Id, string Name, IReadOnlyList<string> Within);

/// <summary>An item.</summary>
/// <param name="Id">Its UUID as hex.</param>
/// <param name="Name">Its name.</param>
/// <param name="Kind">What it is for.</param>
/// <param name="Folders">The UUIDs of the folders it is in, the innermost first.</param>
public sealed record ContentItem(string Id, EntryName Name, ItemKind Kind, IReadOnlyList<string> Folders)
{
    /// <summary>The IDs of the projects it is in.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];
}
