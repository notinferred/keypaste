using Keypaste.Core.Projects;

namespace Keypaste.Core.Upgrades;

/// <summary>What gives a project of an earlier format its calculated ID, read before the upgrade makes or moves an item.</summary>
/// <param name="Root">The root group's UUID, as hex.</param>
/// <param name="Items">Every item outside keypaste's own groups, the Trash's among them.</param>
internal sealed record ProjectIdSeeds(string Root, IReadOnlyList<IdentifiedItem> Items);

/// <summary>What the upgrade writes for the projects of an earlier format.</summary>
/// <param name="Records">Each record made or changed.</param>
/// <param name="Links">Each item's links, by the item's UUID.</param>
internal sealed record ProjectIdPlan(IReadOnlyList<ProjectRecord> Records, IReadOnlyDictionary<string, ItemIdentity> Links);

/// <summary>
/// Gives every project, stage and tagged item of an earlier format its ID (<see cref="ItemIdentity"/>). An ID is calculated from what every
/// copy of the vault holds alike, so copies upgraded apart agree on it; one a record already gave stays, the calculated one beside it.
/// </summary>
/// <remarks>
/// A project of an earlier format was its name, so every record of one name is one project here. A project renamed before the upgrade keeps
/// the IDs a copy that missed the rename would calculate as earlier ones, which refusals follow. A project with no item left outside the
/// Trash was deleted.
/// </remarks>
internal static class ProjectIdUpgrade
{
    internal static ProjectIdPlan Plan(IReadOnlyList<ProjectRecord> records, ProjectIdSeeds seeds, IReadOnlyList<IdentifiedItem> items)
    {
        Dictionary<string, ItemIdentity> links = new(StringComparer.OrdinalIgnoreCase);

        // Links are written by this format alone, so a vault holding one was upgraded already, whatever its format number says now.
        if (items.Any(item => item.Identity is not null))
        {
            return new ProjectIdPlan([], links);
        }

        var tagged = Named(items);
        var live = Named(items.Where(item => !item.InTrash));
        var names = tagged.Keys.Concat(records.Select(record => record.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var taken = ProjectRecords.Taken(records);
        Dictionary<string, (List<ProjectRecord> Records, string? Calculated)> projects = new(StringComparer.Ordinal);

        foreach (var name in names)
        {
            var group = records.Where(record => string.Equals(record.Name, name, StringComparison.Ordinal)).ToList();
            var calculated = Oldest(seeds.Items, item => item.Named.Any(named => named.Project == name)) is { } oldest ? ProjectIds.Calculated(seeds.Root, oldest, name) : null;

            if (group.Count == 0)
            {
                group.Add(new ProjectRecord(calculated ?? ProjectRecord.NewId(taken), name, [], []));
            }

            projects.Add(name, (group, calculated));
        }

        List<ProjectRecord> written = [];

        foreach (var (name, (group, calculated)) in projects)
        {
            var primary = group[0];
            List<ProjectStageId> stages = [.. primary.Stages];
            List<ProjectAlias> same = [.. primary.Same, .. group.Skip(1).Select(other => new ProjectAlias(other.Id, primary.Id))];

            if (calculated is not null)
            {
                same.Add(new ProjectAlias(calculated, primary.Id));
            }

            foreach (var stage in tagged.GetValueOrDefault(name, []).Concat(group.SelectMany(record => record.Stages).Select(held => held.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var given = group.SelectMany(record => record.Stages).Where(held => string.Equals(held.Name, stage, StringComparison.Ordinal)).Select(held => held.Id).ToList();
                var id = calculated is null ? null : ProjectIds.CalculatedStage(calculated, stage);

                if (given.Count == 0)
                {
                    stages.Add(new ProjectStageId(id ?? ProjectRecord.NewId(taken), stage));
                    continue;
                }

                same.AddRange(given.Skip(1).Append(id).OfType<string>().Select(other => new ProjectAlias(other, given[0])));
            }

            written.Add(primary with
            {
                Stages = stages,
                Same = [.. same.Where(alias => !string.Equals(alias.Id, alias.Is, StringComparison.Ordinal)).Distinct()],
                Earlier = live.ContainsKey(name) ? primary.Earlier : [.. primary.Earlier, new ProjectAlias(primary.Id, string.Empty)],
            });
        }

        ProjectPlaces places = new([.. written, .. records.Where(record => !written.Exists(one => one.Entry is not null && one.Entry == record.Entry))]);
        written = [.. written.Select(record => live.ContainsKey(record.Name) ? record with { Earlier = [.. record.Earlier.Concat(Formerly(record, seeds, items, places)).Distinct()] } : record)];

        foreach (var item in items.Where(item => item.Named.Count > 0))
        {
            links[item.Uuid] = new ItemIdentity(item.Uuid, 1,
            [
                .. item.Named.Select(named =>
                {
                    var project = written.Find(record => string.Equals(record.Name, named.Project, StringComparison.Ordinal))!;
                    var stage = projects[named.Project].Records.SelectMany(record => record.Stages).Concat(project.Stages).First(held => string.Equals(held.Name, named.Environment, StringComparison.Ordinal));
                    return new ItemLink(project.Id, stage.Id, ProjectMemberships.TagFor(item, named), live.ContainsKey(named.Project) ? LinkState.Member : LinkState.Left);
                }),
            ]);
        }

        return new ProjectIdPlan(written, links);
    }

    /// <summary>
    /// The IDs a copy that missed a rename made before the upgrade calculates for this project and its stages, from each name the versions of
    /// its items keep. Such a copy may hold an older item of the name than this project does, so the oldest of both is tried.
    /// </summary>
    private static IEnumerable<ProjectAlias> Formerly(ProjectRecord record, ProjectIdSeeds seeds, IReadOnlyList<IdentifiedItem> items, ProjectPlaces places)
    {
        var members = seeds.Items.Where(item => item.Named.Any(named => named.Project == record.Name)).ToList();
        var stageNow = record.Stages.ToLookup(stage => stage.Name, StringComparer.Ordinal);

        foreach (var former in members.SelectMany(member => member.EarlierNamed).Select(named => named.Project).Concat(record.Formerly).Append(record.Name).Distinct(StringComparer.Ordinal))
        {
            bool WasIn(IdentifiedItem item) => item.Named.Concat(item.EarlierNamed).Any(named => named.Project == former);

            foreach (var project in new[] { Oldest(seeds.Items, WasIn), Oldest(members, WasIn) }.OfType<string>().Distinct(StringComparer.Ordinal).Select(oldest => ProjectIds.Calculated(seeds.Root, oldest, former)))
            {
                if (!places.Knows(project))
                {
                    yield return new ProjectAlias(project, record.Id);
                }

                // Each stage a member was in then leads to every stage of this project that member is in now.
                foreach (var alias in members.SelectMany(member => member.EarlierNamed.Where(named => named.Project == former).Select(named => named.Environment)
                        .SelectMany(stage => NowIn(member, stage).Select(now => new ProjectAlias(ProjectIds.CalculatedStage(project, stage), now)))).Distinct())
                {
                    if (!places.Knows(alias.Id))
                    {
                        yield return alias;
                    }
                }
            }
        }

        IEnumerable<string> NowIn(IdentifiedItem member, string stage)
        {
            var now = member.Named.Where(named => named.Project == record.Name).Select(named => named.Environment).ToList();
            return (now.Contains(stage, StringComparer.Ordinal) ? [stage] : now).SelectMany(name => stageNow[name]).Select(held => held.Id);
        }
    }

    private static string? Oldest(IEnumerable<IdentifiedItem> items, Func<IdentifiedItem, bool> isIn) =>
        items.Where(isIn).OrderBy(item => item.Created).ThenBy(item => item.Uuid, StringComparer.OrdinalIgnoreCase).FirstOrDefault()?.Uuid;

    private static Dictionary<string, HashSet<string>> Named(IEnumerable<IdentifiedItem> items) =>
        items.SelectMany(item => item.Named).GroupBy(named => named.Project, StringComparer.Ordinal)
            .ToDictionary(project => project.Key, project => project.Select(named => named.Environment).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
}
