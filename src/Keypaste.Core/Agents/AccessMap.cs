using Keypaste.Core.Projects;

namespace Keypaste.Core.Agents;

/// <summary>One live item as sentences find it.</summary>
/// <param name="Id">Its UUID as hex, lower-case.</param>
/// <param name="Name">Its name.</param>
/// <param name="Tags">Its own tags.</param>
/// <param name="Folders">The UUIDs of the folders it is in as hex, lower-case, the innermost first; none at the top of the vault.</param>
internal sealed record MappedItem(string Id, EntryName Name, IReadOnlyList<string> Tags, IReadOnlyList<string> Folders);

/// <summary>
/// The open vault's projects, stages, folders and items, which sentences are read against. A project is known by its records' IDs and
/// compared by its name, since every record of one name is one project.
/// </summary>
public sealed class AccessMap
{
    private readonly IReadOnlyList<ProjectRecord> _records;
    private readonly IReadOnlyList<ProjectRecord> _earlier;
    private readonly IReadOnlySet<string> _folders;
    private readonly Dictionary<string, MappedItem> _items;
    private readonly ILookup<string, (string Item, string Stage)> _projects;

    internal AccessMap(string vault, IReadOnlyList<ProjectRecord> records, IEnumerable<MappedItem> items, IReadOnlySet<string> folders, IReadOnlyList<ProjectRecord>? earlier = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(vault);

        Vault = vault;
        _records = records;
        _earlier = earlier ?? [];
        _folders = folders;
        _items = [];

        foreach (var item in items)
        {
            _items.TryAdd(item.Id, item);
        }

        _projects = _items.Values
            .SelectMany(item => item.Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => (tag.Project, tag.Environment, item.Id)))
            .ToLookup(member => member.Project!, member => (member.Id, member.Environment!), StringComparer.Ordinal);
    }

    /// <summary>The vault's key.</summary>
    public string Vault { get; }

    /// <summary>Reads the open vault, which writes nothing. It is read again whenever the vault changes, since it doesn't follow it.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="key">The vault's key, as sentences name it.</param>
    /// <returns>The map.</returns>
    public static AccessMap Read(Vault vault, string key)
    {
        ArgumentNullException.ThrowIfNull(vault);

        var (items, folders, records) = vault.ReadAccessPlaces();
        return new AccessMap(key, ProjectRecords.Parse(records), items, folders, ProjectRecords.Earlier(records));
    }

    /// <summary>A request for one field of a live item.</summary>
    /// <param name="agent">The asking agent's name, or null when it has none.</param>
    /// <param name="action">The one thing asked for.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The field.</param>
    /// <param name="kind">The kind of value it holds.</param>
    /// <param name="askedIn">The stage the agent named, or null.</param>
    /// <returns>The request, or null when no live item has the UUID.</returns>
    public AccessRequest? Request(string? agent, AccessActions action, string item, RequestSubject field, RuledType kind, KeyStage? askedIn = null)
    {
        ArgumentNullException.ThrowIfNull(item);

        return _items.TryGetValue(item.ToLowerInvariant(), out var found)
            ? new AccessRequest(agent, action, Vault, found.Id, field, kind) { Name = found.Name, Tags = found.Tags, Folders = found.Folders, AskedIn = askedIn }
            : null;
    }

    /// <summary>Finds what each sentence means in this vault now.</summary>
    /// <param name="sentences">The sentences.</param>
    /// <returns>
    /// What decides requests, holding the sentences to keep in place of <paramref name="sentences"/>: a yes whose place is gone stays ended
    /// only if they are kept.
    /// </returns>
    /// <exception cref="ArgumentException">A sentence names a stage of no project, or a field of no item.</exception>
    public LinkedAccess Follow(AccessSentences sentences)
    {
        ArgumentNullException.ThrowIfNull(sentences);

        List<PlacedSentence> access = [.. sentences.Access.Select(sentence => Place(sentence, sentence.Answer == AccessRule.Allow))];
        List<PlacedSentence> seen = [.. sentences.Seen.Select(sentence => Place(sentence, sentence.Sight == Sight.Shown))];
        var kept = sentences with
        {
            Access = [.. access.Select(placed => (AccessSentence)placed.Sentence)],
            Seen = [.. seen.Select(placed => (SightSentence)placed.Sentence)],
        };

        return new LinkedAccess(Vault, kept, access, seen);
    }

    private PlacedSentence Place(AccessStatement sentence, bool isYes)
    {
        var place = sentence.Place;

        if (!place.IsWhole)
        {
            throw new ArgumentException($"sentence {sentence.Id} names a stage without its project, or a field without its item", nameof(sentence));
        }

        // Another vault's sentence is kept as it is, and covers nothing here.
        if (place.Vault is not null && !string.Equals(place.Vault, Vault, StringComparison.Ordinal))
        {
            return new PlacedSentence(sentence, PlaceState.Linked, null);
        }

        if (place is { Pattern: { } naming, Project: null } && EntryExposure.TryReadProject(naming, out var project, out var stage, out var rest))
        {
            place = place with { Project = project, Stage = stage, Pattern = rest };
            sentence = sentence with { Place = place };
        }

        EntryExposure? pattern = null;

        if (place.Pattern is { } glob && !EntryExposure.TryCreate([glob], out pattern, out _))
        {
            return new PlacedSentence(sentence, PlaceState.Unknown, null);
        }

        var isHere = (place.Item is null || _items.ContainsKey(place.Item)) && (place.Folder is null || _folders.Contains(place.Folder));
        var state = isHere || place.Vault is null ? PlaceState.Linked : PlaceState.Missing;

        if (place.Project is null)
        {
            return new PlacedSentence(sentence, state, null) { Pattern = pattern };
        }

        var last = sentence.Links.FirstOrDefault(link => string.Equals(link.Vault, Vault, StringComparison.Ordinal)) ?? new PlaceLink(Vault, place.Project, place.Stage);
        var (link, found) = FollowLink(last, isYes, isPinned: place.Vault is not null);
        var former = isYes ? [] : Former(link);

        if (former.Count > 0)
        {
            link = link with { Had = [.. link.Had.Union(former.Select(member => member.Item).Where(item => item.Length > 0), StringComparer.Ordinal)] };
        }

        var followed = sentence with
        {
            Links = [.. sentence.Links.Where(held => !string.Equals(held.Vault, Vault, StringComparison.Ordinal)), link],
            Place = place.Vault is null ? place : place with { Project = link.Project, Stage = link.Stage },
        };

        return new PlacedSentence(followed, found is PlaceState.Linked or PlaceState.NotLinked && state == PlaceState.Missing ? state : found, link)
        {
            Pattern = pattern,
            Former = former,
            HoldsInEveryStage = link.Stage is null || !_projects.Contains(link.Project),
        };
    }

    /// <summary>Finds a project or stage by its ID, or by its name while it has none, and what a sentence about it covers now.</summary>
    /// <param name="last">What it was when last found.</param>
    /// <param name="isYes">Whether the sentence loosens, so it ends with its place; any other goes on covering the items it had.</param>
    /// <param name="isPinned">Whether the sentence is about this vault alone, so a project it lacks is a sentence to look at.</param>
    private (PlaceLink Link, PlaceState State) FollowLink(PlaceLink last, bool isYes, bool isPinned)
    {
        if (last.Ended)
        {
            return (last, PlaceState.Ended);
        }

        var named = last.ProjectId is { } id ? ProjectRecords.FindById(_records, id) : null;
        var project = named?.Name ?? NowCalled(last.Project);
        var records = ProjectRecords.Group(_records, project);
        var stage = last.StageId is { } stageId && ProjectRecords.FindStageById(records, stageId) is { } known ? known.Name : last.Stage;
        List<string> now = [.. _projects[project].Where(member => stage is null || string.Equals(member.Stage, stage, StringComparison.Ordinal)).Select(member => member.Item).Distinct(StringComparer.Ordinal)];

        // An ID no record holds, and no item to tell the project by: its name alone may be another project's by now.
        var isPresent = _projects.Contains(project);
        var isUnsure = last.ProjectId is not null && named is null && last.Items.Count == 0;
        List<string> whole = [.. _projects[project].Select(member => member.Item).Distinct(StringComparer.Ordinal)];
        var isAnother = IsReplaced(last.Items, now) || IsReplaced(last.ProjectItems, whole);
        var link = last with
        {
            Project = project,
            Stage = stage,
            ProjectId = named is null && !isUnsure ? ProjectRecords.Find(_records, project)?.Id ?? last.ProjectId : last.ProjectId,
            StageId = stage is null ? null : ProjectRecords.FindStageByName(records, stage)?.Id ?? last.StageId,
        };

        if (isYes)
        {
            // A project with no item leaves nothing in the vault to tell it from one made later, so a yes needs an item there from the start.
            return isAnother || isUnsure || (isPinned && !isPresent) ? (link with { Ended = true }, PlaceState.Ended)
                : isPresent ? (link with { Items = now, ProjectItems = whole }, LinkState(link))
                : (link, PlaceState.NotLinked);
        }

        // A deleted project keeps its record, which lists its items; a stage's own are only those it was last seen with.
        var listed = !isPresent && (stage is null || last.Items.Count == 0) ? records.SelectMany(record => record.Variables).Select(variable => variable.Item.ToLowerInvariant()) : [];
        List<string> held = [.. last.Held.Concat(isAnother ? last.Items : []).Concat(listed).Except(now, StringComparer.Ordinal).Distinct(StringComparer.Ordinal)];
        link = link with
        {
            Held = held,
            Items = now.Count == 0 ? last.Items : now,
            Had = [.. last.Had.Union(last.Items, StringComparer.Ordinal).Union(now, StringComparer.Ordinal)],
            FormerProjects = [.. last.FormerProjects.Append(last.Project).Concat(NamesBefore(records)).Where(name => !string.Equals(name, project, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
            FormerStages = stage is null ? [] : [.. last.FormerStages.Append(last.Stage!).Concat(NamesBefore(records, stage)).Where(name => !string.Equals(name, stage, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)],
            KnownStages = held.Count > 0 && last.KnownStages.Count > 0 ? last.KnownStages : [.. _projects[project].Select(member => member.Stage).Concat(records.SelectMany(record => record.Stages).Select(each => each.Name)).Distinct(StringComparer.Ordinal)],
        };

        return isUnsure || (!isPresent && held.Count == 0 && records.Count == 0) ? (link, isPinned || isUnsure ? PlaceState.Unknown : PlaceState.NotLinked)
            : !isPresent || (now.Count == 0 && held.Count > 0) || held.Exists(_items.ContainsKey) ? (link, PlaceState.Held)
            : (link, LinkState(link));
    }

    /// <summary>
    /// The items an ask or never covers under a name its place had before: all of them while no record gives the name to another project or
    /// stage, and after that those it covered already and those the project's records list.
    /// </summary>
    private HashSet<(string Item, KeyStage Stage)> Former(PlaceLink link)
    {
        HashSet<(string, KeyStage)> former = [];
        var records = ProjectRecords.Group(_records, link.Project);
        var listed = records.SelectMany(record => record.Variables).Select(variable => variable.Item.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var had = link.Had.ToHashSet(StringComparer.Ordinal);

        foreach (var project in link.FormerProjects.Prepend(link.Project))
        {
            var isFormer = !string.Equals(project, link.Project, StringComparison.Ordinal);

            foreach (var (item, stage) in _projects[project])
            {
                var isStage = link.Stage is null || string.Equals(stage, link.Stage, StringComparison.Ordinal);

                if ((!isFormer && isStage) || (!isStage && !link.FormerStages.Contains(stage, StringComparer.Ordinal)))
                {
                    continue;
                }

                var isTaken = isFormer ? ProjectRecords.Find(_records, project) is not null : ProjectRecords.FindStageByName(records, stage) is not null;

                if (!isTaken)
                {
                    former.Add((string.Empty, new KeyStage(project, stage)));
                }

                if (!isTaken || had.Contains(item) || (isFormer && listed.Contains(item)))
                {
                    former.Add((item, new KeyStage(project, stage)));
                }
            }
        }

        return former;
    }

    /// <summary>The names a project's records had before, in this copy of the vault or in one merged into it.</summary>
    private IEnumerable<string> NamesBefore(IReadOnlyList<ProjectRecord> records) =>
        records.SelectMany(record => record.Formerly).Concat(_earlier.Where(version => records.Any(record => string.Equals(record.Id, version.Id, StringComparison.Ordinal))).SelectMany(version => version.Formerly.Append(version.Name)));

    /// <summary>The names one of its stages had before, by the IDs its records give the stage.</summary>
    private IEnumerable<string> NamesBefore(IReadOnlyList<ProjectRecord> records, string stage)
    {
        var ids = records.SelectMany(record => record.Stages).Where(held => string.Equals(held.Name, stage, StringComparison.Ordinal)).Select(held => held.Id).ToHashSet(StringComparer.Ordinal);
        return _earlier.SelectMany(version => version.Stages).Where(held => ids.Contains(held.Id)).Select(held => held.Name);
    }

    /// <summary>Whether none of the items a place had is there now, as when it was deleted and another made under its name.</summary>
    private static bool IsReplaced(IReadOnlyList<string> had, IReadOnlyList<string> now) => had.Count > 0 && !had.Intersect(now, StringComparer.Ordinal).Any();

    private static PlaceState LinkState(PlaceLink link) =>
        link.ProjectId is null || (link.Stage is not null && link.StageId is null) ? PlaceState.NotLinked : PlaceState.Linked;

    /// <summary>The project a name means now: its own while anything uses it, otherwise the one project that was called that before.</summary>
    private string NowCalled(string project) =>
        !_projects.Contains(project)
        && ProjectRecords.Find(_records, project) is null
        && _records.Where(record => record.Formerly.Contains(project, StringComparer.Ordinal)).Select(record => record.Name).Distinct(StringComparer.Ordinal).ToList() is [var renamed]
            ? renamed
            : project;
}
