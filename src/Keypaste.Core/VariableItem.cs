namespace Keypaste.Core;

/// <summary>A project variable that is an item of its own in its project's folder, as <see cref="EnvStore"/> creates one. Names only, never a value.</summary>
/// <param name="Name">The item, with its UUID.</param>
/// <param name="Stages">Every stage its own tags put it in, its folder's project first and each project's stages in the order a listing gives them.</param>
/// <remarks>
/// Such an item is reached through its project, so a list of the vault's items may leave it out. An item that only takes part in a project,
/// or whose tag no longer puts it in its folder's project, is none.
/// </remarks>
public sealed record VariableItem(EntryName Name, IReadOnlyList<ProjectMembership> Stages)
{
    /// <summary>The stages an item is a variable of, when the item is a variable's own.</summary>
    /// <param name="groupNames">The item's groups' own names from the top of the vault down.</param>
    /// <param name="title">The item's title.</param>
    /// <param name="tags">The item's own tags.</param>
    /// <param name="fieldNames">The names of the item's own fields and attachments, either of which holds a variable.</param>
    /// <returns>Its stages; empty for any other item.</returns>
    internal static IReadOnlyList<ProjectMembership> StagesOf(IReadOnlyList<string> groupNames, string title, IEnumerable<string> tags, IEnumerable<string> fieldNames)
    {
        List<ProjectTag> members = [.. tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member)];

        if (members.Find(tag => EnvConvention.IsHomeGroup(groupNames, tag.Project!))?.Project is not { } home
            || !fieldNames.Any(name => EnvConvention.IsTitledVariable(name, title)))
        {
            return [];
        }

        return
        [
            .. members
                .Select(tag => new ProjectMembership(tag.Project!, tag.Environment!))
                .Distinct()
                .GroupBy(stage => stage.Project, StringComparer.Ordinal)
                .OrderBy(project => !string.Equals(project.Key, home, StringComparison.Ordinal))
                .ThenBy(project => project.Key, StringComparer.Ordinal)
                .SelectMany(project => ProjectCatalog.InStageOrder(project, stage => stage.Environment)),
        ];
    }
}
