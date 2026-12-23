namespace Keypaste.Core;

/// <summary>A project variable that is an item of its own in its project's folder, as <see cref="EnvStore"/> creates one. Names only, never a value.</summary>
/// <param name="Name">The item, with its UUID.</param>
/// <param name="Variable">What names it beside its stages: the variable's name, or the item's stored title when another item of that name is in the same stages.</param>
/// <param name="Stages">Every stage its own tags put it in, its folder's project first and each project's stages in the order a listing gives them.</param>
/// <remarks>
/// Such an item is reached through its project, so a list of the vault's items may leave it out. An item that only takes part in a project,
/// or whose tag no longer puts it in its folder's project, is none. One left holding nothing at all, as <see cref="EnvStore.Remove"/> leaves a
/// stage's last item, is still its project's, and is none once anything is put in it.
/// </remarks>
public sealed record VariableItem(EntryName Name, string Variable, IReadOnlyList<ProjectMembership> Stages)
{
    /// <summary>The vault's variable items, each named so that no two read the same: a second item's number goes only while the stages tell the two apart.</summary>
    /// <param name="items">Every variable item of one vault, as <see cref="Of"/> reads each.</param>
    /// <returns>The items, in the same order.</returns>
    internal static IReadOnlyList<VariableItem> ToldApart(IReadOnlyList<VariableItem> items)
    {
        var alike = items.CountBy(Shown).Where(shown => shown.Value > 1).Select(shown => shown.Key).ToHashSet();

        return [.. items.Select(item => alike.Contains(Shown(item)) ? item with { Variable = item.Name.Title } : item)];

        static (string Variable, string Stages) Shown(VariableItem item) =>
            (item.Variable, string.Join('\n', item.Stages.Select(stage => stage.ToString()).Order(StringComparer.Ordinal)));
    }

    /// <summary>An item as the variable it is of its own, or null for any other item.</summary>
    /// <param name="name">The item.</param>
    /// <param name="groupNames">The item's groups' own names from the top of the vault down.</param>
    /// <param name="tags">The item's own tags.</param>
    /// <param name="variables">The names of the item's fields and attachments that a project lists as variables.</param>
    /// <param name="isEmpty">Whether the item holds nothing but its title.</param>
    /// <returns>The variable.</returns>
    internal static VariableItem? Of(EntryName name, IReadOnlyList<string> groupNames, IEnumerable<string> tags, IEnumerable<string> variables, bool isEmpty)
    {
        List<ProjectTag> members = [.. tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member)];

        if (members.Find(tag => EnvConvention.IsHomeGroup(groupNames, tag.Project!))?.Project is not { } home
            || EnvConvention.TitledVariable(name.Title) is not { } variable
            || !(isEmpty || variables.Contains(variable, StringComparer.Ordinal)))
        {
            return null;
        }

        return new VariableItem(
            name,
            variable,
            [
                .. members
                    .Select(tag => new ProjectMembership(tag.Project!, tag.Environment!))
                    .Distinct()
                    .GroupBy(stage => stage.Project, StringComparer.Ordinal)
                    .OrderBy(project => !string.Equals(project.Key, home, StringComparison.Ordinal))
                    .ThenBy(project => project.Key, StringComparer.Ordinal)
                    .SelectMany(project => ProjectCatalog.InStageOrder(project, stage => stage.Environment)),
            ]);
    }
}
