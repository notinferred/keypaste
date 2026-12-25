namespace Keypaste.Core;

/// <summary>A project variable that is an item of its own in its project's folder, as <see cref="EnvStore"/> creates one. Names only, never a value.</summary>
/// <param name="Name">The item, with its UUID.</param>
/// <param name="Variable">What names it beside its stages: the variable's name, or the item's stored title when another item of that name has the same <see cref="Where"/>.</param>
/// <param name="Stages">Every stage its own tags put it in, its folder's project first and each project's stages in the order a listing gives them.</param>
/// <remarks>
/// Such an item is reached through its project, so a list of the vault's items may leave it out. An item that only takes part in a project,
/// or whose tag no longer puts it in its folder's project, is none. One left holding nothing at all, as <see cref="EnvStore.Remove"/> leaves a
/// stage's last item, is still its project's, and is none once anything is put in it. So is the empty item that holds open an environment with no
/// value yet (<see cref="EnvConvention.EnvironmentHolder"/>).
/// </remarks>
public sealed record VariableItem(EntryName Name, string Variable, IReadOnlyList<ProjectMembership> Stages)
{
    /// <summary>Where the item is in short, which stands beside its name wherever one line names it.</summary>
    public StageSummary Where { get; } = StageSummary.Of(Stages);

    /// <summary>The vault's variable items, each named so that no two read the same: a second item's number goes only while what stands beside the name tells the two apart.</summary>
    /// <param name="items">Every variable item of one vault, as <see cref="Of"/> reads each.</param>
    /// <returns>The items, in the same order.</returns>
    internal static IReadOnlyList<VariableItem> ToldApart(IReadOnlyList<VariableItem> items)
    {
        var alike = items.CountBy(item => (item.Variable, item.Where)).Where(shown => shown.Value > 1).Select(shown => shown.Key).ToHashSet();

        return [.. items.Select(item => alike.Contains((item.Variable, item.Where)) ? item with { Variable = item.Name.Title } : item)];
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
            || (isEmpty && EnvConvention.IsEnvironmentHolder(name.Title) ? name.Title : EnvConvention.TitledVariable(name.Title)) is not { } variable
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

/// <summary>A variable item's stages in short: the one it is in, or how many and in which project or how many projects.</summary>
/// <param name="Stages">How many stages.</param>
/// <param name="Projects">How many projects they are in.</param>
/// <param name="Project">The project, or null when there are several.</param>
/// <param name="Stage">The stage, or null when there are several.</param>
public sealed record StageSummary(int Stages, int Projects, string? Project, string? Stage)
{
    internal static StageSummary Of(IReadOnlyList<ProjectMembership> stages)
    {
        List<string> projects = [.. stages.Select(stage => stage.Project).Distinct(StringComparer.Ordinal)];

        return new StageSummary(stages.Count, projects.Count, projects is [var project] ? project : null, stages is [var only] ? only.Environment : null);
    }
}
