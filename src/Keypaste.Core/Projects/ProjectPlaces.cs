namespace Keypaste.Core.Projects;

/// <summary>One stage of a project, by every ID it has.</summary>
/// <param name="Key">What every ID of the stage leads to.</param>
/// <param name="Id">The ID the project's first record gives it.</param>
/// <param name="Names">Its name in each record, the first record's first.</param>
/// <param name="IsLive">Whether no copy deleted it or its project.</param>
/// <param name="Formerly">Its names before a rename.</param>
internal sealed record StagePlace(string Key, string Id, IReadOnlyList<string> Names, bool IsLive, IReadOnlyList<string> Formerly);

/// <summary>One project, by every ID it has: every record sharing an ID is one project's.</summary>
/// <param name="Key">What every ID of the project leads to.</param>
/// <param name="Records">Its records, the primary first.</param>
/// <param name="Stages">Its stages. Two with one name are two stages, until they share an ID.</param>
/// <param name="IsLive">Whether no copy deleted it.</param>
internal sealed record ProjectPlace(string Key, IReadOnlyList<ProjectRecord> Records, IReadOnlyList<StagePlace> Stages, bool IsLive)
{
    /// <summary>The ID a link to it is written with.</summary>
    internal string Id => Records[0].Id;

    /// <summary>Its name in each record, the primary's first.</summary>
    internal IReadOnlyList<string> Names { get; } = [.. Records.Select(record => record.Name).Distinct(StringComparer.Ordinal)];

    /// <summary>Whether a tag spelling <paramref name="name"/> means it.</summary>
    internal bool IsNamed(string name) => Names.Contains(name, StringComparer.Ordinal);

    /// <summary>Whether it went by <paramref name="name"/> before a rename.</summary>
    internal bool WasNamed(string name) => Records.Any(record => record.Formerly.Contains(name, StringComparer.Ordinal));

    /// <summary>Its live stages a tag spelling <paramref name="name"/> means.</summary>
    internal IReadOnlyList<StagePlace> LiveStages(string name) => [.. Stages.Where(stage => stage.IsLive && stage.Names.Contains(name, StringComparer.Ordinal))];

    /// <summary>Its live stages that had <paramref name="name"/> before a rename a tag may have missed, when none has it now.</summary>
    internal IReadOnlyList<StagePlace> LiveStagesOnce(string name) =>
        LiveStages(name).Count > 0 ? [] : [.. Stages.Where(stage => stage.IsLive && stage.Formerly.Contains(name, StringComparer.Ordinal))];
}

/// <summary>Every project the vault's records hold, found by any of its IDs or by its name.</summary>
internal sealed class ProjectPlaces
{
    private readonly Dictionary<string, string> _joined = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProjectPlace> _byKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (ProjectPlace Project, StagePlace Stage)> _stages = new(StringComparer.Ordinal);
    private readonly ILookup<string, string> _followed;
    private readonly HashSet<string> _known;
    private readonly HashSet<string> _deleted;

    internal ProjectPlaces(IReadOnlyList<ProjectRecord> records)
    {
        foreach (var alias in records.SelectMany(record => record.Same))
        {
            var one = KeyOf(alias.Id);
            var other = KeyOf(alias.Is);

            if (!string.Equals(one, other, StringComparison.Ordinal))
            {
                _joined[one] = other;
            }
        }

        var earlier = records.SelectMany(record => record.Earlier).Distinct().ToList();
        _deleted = earlier.Where(alias => alias.Is.Length == 0).Select(alias => KeyOf(alias.Id)).ToHashSet(StringComparer.Ordinal);
        _followed = earlier.Where(alias => alias.Is.Length > 0).ToLookup(alias => KeyOf(alias.Id), alias => KeyOf(alias.Is), StringComparer.Ordinal);

        foreach (var group in records.GroupBy(record => KeyOf(record.Id), StringComparer.Ordinal))
        {
            var live = !_deleted.Contains(group.Key);
            List<StagePlace> stages =
            [
                .. group.SelectMany(record => record.Stages).GroupBy(stage => KeyOf(stage.Id), StringComparer.Ordinal)
                    .Select(stage => new StagePlace(stage.Key, stage.First().Id, [.. stage.Select(each => each.Name).Distinct(StringComparer.Ordinal)], live && !_deleted.Contains(stage.Key), [.. stage.SelectMany(each => each.Formerly).Distinct(StringComparer.Ordinal)])),
            ];
            ProjectPlace project = new(group.Key, [.. group], stages, live);
            _byKey.Add(group.Key, project);

            foreach (var stage in stages)
            {
                _stages.TryAdd(stage.Key, (project, stage));
            }
        }

        Projects = [.. _byKey.Values];
        _known = records.SelectMany(record => record.Stages.Select(stage => stage.Id)
                .Concat(record.Same.Concat(record.Earlier).SelectMany(alias => new[] { alias.Id, alias.Is }))
                .Prepend(record.Id))
            .Where(id => id.Length > 0)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Every project, in its primary record's order.</summary>
    internal IReadOnlyList<ProjectPlace> Projects { get; }

    /// <summary>What an ID leads to: the same for every ID of one project or stage, and itself for one no record joins to another.</summary>
    internal string KeyOf(string id)
    {
        while (_joined.TryGetValue(id, out var next))
        {
            id = next;
        }

        return id;
    }

    /// <summary>Whether a record holds the ID, as a project's, a stage's, or another or earlier one of either.</summary>
    internal bool Knows(string id) => _known.Contains(id);

    /// <summary>Whether a project or stage was itself deleted, by its key; a stage of a deleted project only when it went first.</summary>
    internal bool IsDeleted(string key) => _deleted.Contains(key);

    /// <summary>The project a key leads to, or null when no record holds it.</summary>
    internal ProjectPlace? Find(string key) => _byKey.GetValueOrDefault(key);

    /// <summary>The live projects a tag spelling <paramref name="name"/> means: more than one while two made apart share a name.</summary>
    internal IReadOnlyList<ProjectPlace> LiveNamed(string name) => [.. Projects.Where(project => project.IsLive && project.IsNamed(name))];

    /// <summary>
    /// The live projects a tag no link explains may mean: those of the name, and those that had it before a rename the tag may have missed.
    /// </summary>
    internal IReadOnlyList<ProjectPlace> LiveMeant(string name) => [.. Projects.Where(project => project.IsLive && (project.IsNamed(name) || project.WasNamed(name)))];

    /// <summary>A tag written before its project or stage was renamed, as it is spelled now, or as it was where no one project is meant.</summary>
    /// <param name="tag">The tag.</param>
    /// <param name="links">The links that say which project had the name then, where another has it now.</param>
    internal string TagNow(string tag, IReadOnlyCollection<ItemLink> links)
    {
        if (ProjectTag.Read(tag) is not { Kind: ProjectTagKind.Member, Project: { } name, Environment: { } environment }
            || Meant(Projects.Where(each => each.IsNamed(name) || each.WasNamed(name)), each => links.Any(link => KeyOf(link.Project) == each.Key), each => each.IsLive, each => each.IsNamed(name)) is not { } project)
        {
            return tag;
        }

        var stage = Meant(
            project.Stages.Where(each => each.Names.Concat(each.Formerly).Contains(environment, StringComparer.Ordinal)),
            each => links.Any(link => KeyOf(link.Stage) == each.Key),
            each => each.IsLive,
            each => each.Names.Contains(environment, StringComparer.Ordinal));
        var isSpelled = project.IsNamed(name) && (stage is null || stage.Names.Contains(environment, StringComparer.Ordinal));

        return !isSpelled && ProjectTag.TryFor(project.IsNamed(name) ? name : project.Names[0], stage is null || stage.Names.Contains(environment, StringComparer.Ordinal) ? environment : stage.Names[0], out var now, out _)
            ? now
            : tag;
    }

    /// <summary>The one candidate left once each sign, the strongest first, has ruled out those without it, or null.</summary>
    private static T? Meant<T>(IEnumerable<T> candidates, params ReadOnlySpan<Predicate<T>> signs)
        where T : class
    {
        List<T> left = [.. candidates];

        foreach (var sign in signs)
        {
            left = left.FindAll(sign) is { Count: > 0 } matching ? matching : left;
        }

        return left is [var one] ? one : null;
    }

    /// <summary>
    /// The projects and stages an earlier ID stands for now, which refusals and references follow and nothing else: a stage's own, or its
    /// project's whole when only the project's ID was followed.
    /// </summary>
    internal IReadOnlyList<(string Project, string? Stage)> Followed(string project, string? stage)
    {
        if (stage is not null)
        {
            List<(string, string?)> stages = [.. FollowedStages(stage).Select(key => (_stages[key].Project.Key, (string?)key))];

            if (stages.Count > 0)
            {
                return stages;
            }
        }

        return [.. Reached(project).Select(key => (key, (string?)null))];
    }

    /// <summary>Whether a record holds a stage, by its key.</summary>
    internal bool HasStage(string key) => _stages.ContainsKey(key);

    /// <summary>The stages an earlier stage's ID stands for now.</summary>
    internal IReadOnlyList<string> FollowedStages(string stage) => [.. Reached(stage).Where(_stages.ContainsKey)];

    private List<string> Reached(string from)
    {
        List<string> reached = [];
        Queue<string> next = new([from]);

        while (next.TryDequeue(out var key))
        {
            foreach (var to in _followed[key].Where(to => !string.Equals(to, from, StringComparison.Ordinal) && !reached.Contains(to, StringComparer.Ordinal)))
            {
                reached.Add(to);
                next.Enqueue(to);
            }
        }

        return reached;
    }
}
