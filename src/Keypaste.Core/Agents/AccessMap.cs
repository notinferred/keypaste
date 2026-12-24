using Keypaste.Core.Projects;

namespace Keypaste.Core.Agents;

/// <summary>One live item as sentences find it.</summary>
/// <param name="Id">Its UUID as hex, lower-case.</param>
/// <param name="Name">Its name, or null for one not made yet, which no pattern matches.</param>
/// <param name="Tags">Its own tags.</param>
/// <param name="Folders">The UUIDs of the folders it is in as hex, lower-case, the innermost first; none at the top of the vault.</param>
internal sealed record MappedItem(string Id, EntryName? Name, IReadOnlyList<string> Tags, IReadOnlyList<string> Folders);

/// <summary>
/// The open vault's projects, stages, folders and items, which sentences are read against. A project is known by its records' IDs and
/// their last deletion, and compared by its name, since every record of one name is one project.
/// </summary>
internal sealed class AccessMap
{
    private static readonly IReadOnlySet<(string, KeyStage?)> _none = new HashSet<(string, KeyStage?)>();

    private readonly IReadOnlyList<ProjectRecord> _records;
    private readonly IReadOnlyList<ProjectRecord> _earlier;
    private readonly IReadOnlySet<string> _folders;
    private readonly ILookup<string, MappedItem> _items;
    private readonly ILookup<string, (string Item, string Stage)> _projects;

    internal AccessMap(string vault, IReadOnlyList<ProjectRecord> records, IEnumerable<MappedItem> items, IReadOnlySet<string> folders, IReadOnlyList<ProjectRecord>? earlier = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(vault);

        Vault = vault;
        _records = records;
        _earlier = earlier ?? [];
        _folders = folders;
        _items = items.ToLookup(item => item.Id, StringComparer.Ordinal);
        _projects = _items.SelectMany(same => same)
            .SelectMany(item => item.Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => (tag.Project, tag.Environment, item.Id)))
            .ToLookup(member => member.Project!, member => (member.Id, member.Environment!), StringComparer.Ordinal);
    }

    internal string Vault { get; }

    internal static AccessMap Read(Vault vault)
    {
        var (id, items, folders, records) = vault.ReadAccessPlaces();
        return new AccessMap(id, ProjectRecords.Parse(records), items, folders, ProjectRecords.Earlier(records));
    }

    /// <summary>Finds what each sentence means in this vault now.</summary>
    internal LinkedAccess Follow(AccessSentences sentences)
    {
        if (sentences.Seen.FirstOrDefault(sentence => sentence.Place.InSight) is { } circular)
        {
            throw new ArgumentException($"sentence {circular.Id} says what is seen by what is seen", nameof(sentences));
        }

        List<PlacedSentence> access = [.. sentences.Access.Select(Place)];
        List<PlacedSentence> seen = [.. sentences.Seen.Select(Place)];
        var hasChanged = access.Zip(sentences.Access).Any(pair => !ReferenceEquals(pair.First.Sentence, pair.Second))
            || seen.Zip(sentences.Seen).Any(pair => !ReferenceEquals(pair.First.Sentence, pair.Second));
        var kept = hasChanged
            ? sentences with { Access = [.. access.Select(placed => (AccessSentence)placed.Sentence)], Seen = [.. seen.Select(placed => (SightSentence)placed.Sentence)] }
            : sentences;

        return new LinkedAccess(this, kept, hasChanged, access, seen);
    }

    /// <summary>The live items with a UUID: one, unless another app copied an item with its UUID.</summary>
    internal IReadOnlyList<MappedItem> Find(string id) => [.. _items[id.ToLowerInvariant()]];

    /// <summary>Finds what one sentence means in this vault now.</summary>
    internal PlacedSentence Place(AccessStatement sentence)
    {
        var place = sentence.Place;

        if (!place.IsWhole)
        {
            throw new ArgumentException($"sentence {sentence.Id} has a place whose parts don't go together", nameof(sentence));
        }

        // Another vault's sentence is kept as it is, and covers nothing here.
        if (place.Vault is not null && !string.Equals(place.Vault, Vault, StringComparison.Ordinal))
        {
            return new PlacedSentence(sentence, place, PlaceState.Found);
        }

        if (place is { Pattern: { } naming, Project: null } && EntryExposure.TryReadProject(naming, out var project, out var stage, out var rest))
        {
            place = place with { Project = project, Stage = stage, Pattern = rest };
        }

        EntryExposure? pattern = null;

        if (place.Pattern is { } glob && !EntryExposure.TryCreate([glob], out pattern, out _))
        {
            return new PlacedSentence(sentence, place, PlaceState.Unknown);
        }

        var isYes = new PlacedSentence(sentence, place, PlaceState.Found).Answer == AccessRule.Allow;
        var last = sentence.Links.FirstOrDefault(link => string.Equals(link.Vault, Vault, StringComparison.Ordinal));
        var placed = last is { IsReplaced: true } || (last is null && sentence.IsNameReplaced) ? new PlacedSentence(sentence, place, PlaceState.Found) { IsReplaced = true }
            : place.Project is not null ? isYes ? YesInProject(sentence, place, last) : InProject(sentence, place, last)
            : place.Folder is { } folder ? InFolder(sentence, place, folder, last, isYes)
            : new PlacedSentence(sentence, place, PlaceState.Found);

        var isItemGone = place is { Item: { } item, Vault: not null } && !_items.Contains(item);
        return placed with { Pattern = pattern, State = placed.State == PlaceState.Found && isItemGone ? PlaceState.Missing : placed.State };
    }

    /// <summary>A folder deleted takes a yes with it, and leaves an ask or never on the items that were in it.</summary>
    private PlacedSentence InFolder(AccessStatement sentence, AccessPlace place, string folder, PlaceLink? last, bool isYes)
    {
        var isThere = _folders.Contains(folder);

        if (isYes || (!isThere && last is null))
        {
            return new PlacedSentence(sentence, place, isThere || place.Vault is null ? PlaceState.Found : PlaceState.Missing);
        }

        last ??= new PlaceLink(Vault, null, null);
        var link = isThere ? last with { Items = Remembered(last.Items, [.. _items.SelectMany(same => same).Where(item => item.Folders.Contains(folder, StringComparer.Ordinal)).Select(item => item.Id)]) } : last;

        return new PlacedSentence(Kept(sentence, link), place, isThere ? PlaceState.Found : link.Items.Count > 0 ? PlaceState.Held : PlaceState.Missing)
        {
            Held = isThere ? _none : link.Items.SelectMany(InEveryStage).ToHashSet(),
        };
    }

    /// <summary>
    /// A yes is about the project whose ID it got when it was written, until that project is deleted: with no ID to go by, nothing tells it
    /// from another of its name. A stage of it is the same way.
    /// </summary>
    private PlacedSentence YesInProject(AccessStatement sentence, AccessPlace place, PlaceLink? last)
    {
        if (place.Vault is null)
        {
            return new PlacedSentence(sentence, place, PlaceState.Missing);
        }

        var own = last is null ? ProjectRecords.Find(_records, place.Project!) : Own(last);
        IReadOnlyList<ProjectRecord> records = own is null ? [] : ProjectRecords.Group(_records, own.Name);
        var stage = place.Stage is null ? null
            : last is null ? ProjectRecords.FindStageByName(records, place.Stage)
            : last.StageId is { } id ? ProjectRecords.FindStageById(records, id) : null;
        var link = last ?? new PlaceLink(Vault, place.Project, place.Stage) { ProjectId = own?.Id, StageId = stage?.Id, Life = own?.Life };
        var isLost = link.IsLost || own is null || (place.Stage is not null && stage is null) || !string.Equals(own.Life, link.Life, StringComparison.Ordinal);

        link = isLost ? link with { IsLost = true } : link with { Project = own!.Name, Stage = stage?.Name };
        return new PlacedSentence(Kept(sentence, link), place with { Project = link.Project, Stage = link.Stage }, isLost ? PlaceState.Ended : PlaceState.Found);
    }

    /// <summary>An ask or never goes on for the project it was about, or for the items that had once it is gone, and for one made again under the name until the person answers for that.</summary>
    private PlacedSentence InProject(AccessStatement sentence, AccessPlace place, PlaceLink? last)
    {
        if (last is null)
        {
            var called = NowCalled(place.Project!);

            // One about every vault says nothing of a vault without the project, while one about this vault is about something that isn't found.
            if (called is not [var only] || (!_projects.Contains(only) && ProjectRecords.Find(_records, only) is null))
            {
                return new PlacedSentence(sentence, place, called.Count > 1 || place.Vault is not null ? PlaceState.Unknown : PlaceState.Found);
            }

            place = place with { Project = only };
        }

        var own = last?.ProjectId is not null ? Own(last) : ProjectRecords.Find(_records, last?.Project ?? place.Project!);
        var project = own?.Name ?? last?.Project ?? place.Project!;
        List<string> whole = [.. _projects[project].Select(member => member.Item).Distinct(StringComparer.Ordinal)];
        var isDeleted = own?.Life is { } life && (last is null ? whole.Count == 0 : !string.Equals(life, last.Life, StringComparison.Ordinal));
        var isAnother = last is not null && (own is null || last.ProjectId is null) && (whole.Count == 0 ? own is null : IsElsewhere(last.Items, whole));

        last ??= new PlaceLink(Vault, project, place.Stage);
        var isLost = last.IsLost || isDeleted || isAnother;
        var link = last.IsLost ? last
            : isLost ? last with { IsLost = true, Items = [.. last.Items.Concat(isDeleted ? Retired(own!, last) : []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)] }
            : Following(last, own, project, whole.Count > 0);
        var held = isLost ? [.. link.Items.SelectMany(InEveryStage)] : Elsewhere(link, last);

        return new PlacedSentence(Kept(sentence, link), place with { Project = link.Project, Stage = link.Stage }, !isLost ? held.Count > 0 ? PlaceState.Held : PlaceState.Found : own is null && link.Items.Count == 0 ? PlaceState.Unknown : PlaceState.Held)
        {
            Held = held,
            IsLost = isLost,
        };
    }

    /// <summary>What an ask or never's place is now, its project found.</summary>
    private PlaceLink Following(PlaceLink last, ProjectRecord? own, string project, bool isPresent)
    {
        var records = ProjectRecords.Group(_records, project);
        var stage = last.StageId is { } id && ProjectRecords.FindStageById(records, id) is { } known ? known.Name : last.Stage;
        var link = last with
        {
            Project = project,
            Stage = stage,
            ProjectId = own?.Id ?? last.ProjectId,
            StageId = stage is null ? null : ProjectRecords.FindStageByName(records, stage)?.Id ?? last.StageId,
            Life = own is null ? last.Life : own.Life,
            FormerProjects = Names(last.FormerProjects.Append(last.Project!).Concat(NamesBefore(records)), project),
            FormerStages = stage is null ? [] : Names(last.FormerStages.Append(last.Stage!).Concat(NamesBefore(records, stage)), stage),
        };
        List<string> now = [.. _projects[project].Where(member => stage is null || string.Equals(member.Stage, stage, StringComparison.Ordinal)).Select(member => member.Item)];

        // A stage without keys may be one that another app gave a new name, so what is known of it stays.
        if (!isPresent || (stage is not null && now.Count == 0 && last.Items.Count > 0))
        {
            return link;
        }

        return link with
        {
            Items = Remembered(last.Items, [.. now, .. Former(link, last.Items).Select(member => member.Item).Where(item => item.Length > 0)]),
            KnownStages = stage is null ? [] : [.. _projects[project].Select(member => member.Stage).Concat(records.SelectMany(record => record.Stages).Select(each => each.Name)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
        };
    }

    /// <summary>What an ask or never covers outside its place as it is now called: what is under a former name, and a stage's keys once it was emptied, in a stage that wasn't there before.</summary>
    private HashSet<(string Item, KeyStage? Stage)> Elsewhere(PlaceLink link, PlaceLink last)
    {
        var held = Former(link, last.Items);

        if (link.Stage is not null && link.KnownStages.Count > 0)
        {
            held.UnionWith(link.Items.SelectMany(InEveryStage)
                .Where(member => member.Stage is { } stage && string.Equals(stage.Project, link.Project, StringComparison.Ordinal) && !link.KnownStages.Contains(stage.Stage, StringComparer.Ordinal)));
        }

        return held;
    }

    /// <summary>
    /// The items an ask or never covers under a name its place had before, each with the project and stage it is there in: all of them while
    /// no record gives the name to another project or stage, and after that those it covered already and those the project's records list.
    /// An empty item is one to be made.
    /// </summary>
    private HashSet<(string Item, KeyStage? Stage)> Former(PlaceLink link, IReadOnlyList<string> items)
    {
        HashSet<(string, KeyStage?)> former = [];
        var records = ProjectRecords.Group(_records, link.Project!);
        var listed = records.SelectMany(record => record.Variables).Select(variable => variable.Item.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

        foreach (var name in link.FormerProjects.Prepend(link.Project!))
        {
            var isFormer = !string.Equals(name, link.Project, StringComparison.Ordinal);

            foreach (var (item, heldIn) in _projects[name])
            {
                var isStage = link.Stage is null || string.Equals(heldIn, link.Stage, StringComparison.Ordinal);

                if ((!isFormer && isStage) || (!isStage && !link.FormerStages.Contains(heldIn, StringComparer.Ordinal)))
                {
                    continue;
                }

                var isTaken = isFormer ? ProjectRecords.Find(_records, name) is not null : ProjectRecords.FindStageByName(records, heldIn) is not null;

                if (!isTaken)
                {
                    former.Add((string.Empty, new KeyStage(name, heldIn)));
                }

                if (!isTaken || items.Contains(item, StringComparer.Ordinal) || (isFormer && listed.Contains(item)))
                {
                    former.Add((item, new KeyStage(name, heldIn)));
                }
            }
        }

        return former;
    }

    /// <summary>The record a sentence was linked to; none where copies of it have several names and none is the one it had.</summary>
    private ProjectRecord? Own(PlaceLink link)
    {
        List<ProjectRecord> named = [.. _records.Where(record => string.Equals(record.Id, link.ProjectId, StringComparison.Ordinal))];
        return ProjectRecords.Find(named, link.Project!) ?? (named.TrueForAll(record => string.Equals(record.Name, named[0].Name, StringComparison.Ordinal)) ? named.FirstOrDefault() : null);
    }

    /// <summary>What the first deletion since a sentence was followed took from its place, or the last one for a sentence never followed before.</summary>
    private static IEnumerable<string> Retired(ProjectRecord own, PlaceLink last)
    {
        List<string> deletions = [.. own.Retired.Select(row => row.Deletion).Distinct(StringComparer.Ordinal)];
        var deletion = last.ProjectId is null ? deletions[^1] : deletions[Math.Min(last.Life is null ? 0 : deletions.IndexOf(last.Life) + 1, deletions.Count - 1)];
        var stage = last.StageId ?? (last.Stage is { } name ? ProjectRecords.FindStageByName([own], name)?.Id : null);

        return own.Retired
            .Where(row => row.Item.Length > 0 && string.Equals(row.Deletion, deletion, StringComparison.Ordinal) && (stage is null || string.Equals(row.Stage, stage, StringComparison.Ordinal)))
            .Select(row => row.Item);
    }

    /// <summary>An item in each stage it is in now, or in none.</summary>
    private IEnumerable<(string Item, KeyStage? Stage)> InEveryStage(string item) =>
        _items[item].SelectMany(AccessRequest.StagesOf).Select(stage => (item, stage));

    private AccessStatement Kept(AccessStatement sentence, PlaceLink link)
    {
        var at = sentence.Links.ToList().FindIndex(held => string.Equals(held.Vault, Vault, StringComparison.Ordinal));
        return at < 0 ? sentence with { Links = [.. sentence.Links, link] }
            : sentence.Links[at] == link ? sentence
            : sentence with { Links = [.. sentence.Links.Select((held, index) => index == at ? link : held)] };
    }

    /// <summary>Whether a place's items are live but none is in it, so that another took its name.</summary>
    private bool IsElsewhere(IReadOnlyList<string> had, List<string> now) =>
        had.Any(_items.Contains) && !had.Intersect(now, StringComparer.Ordinal).Any();

    /// <summary>What an ask or never covers now and what it covered that is in Trash, in an order that never changes by itself.</summary>
    private List<string> Remembered(IEnumerable<string> had, IEnumerable<string> now) =>
        [.. had.Where(item => !_items.Contains(item)).Concat(now).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    private static List<string> Names(IEnumerable<string> before, string now) =>
        [.. before.Where(name => !string.Equals(name, now, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>The names a project's records had before, in this copy of the vault or in one merged into it.</summary>
    private IEnumerable<string> NamesBefore(IReadOnlyList<ProjectRecord> records) =>
        records.SelectMany(record => record.Formerly).Concat(_earlier.Where(version => records.Any(record => string.Equals(record.Id, version.Id, StringComparison.Ordinal))).SelectMany(version => version.Formerly.Append(version.Name)));

    /// <summary>The names one of its stages had before, by the IDs its records give the stage.</summary>
    private IEnumerable<string> NamesBefore(IReadOnlyList<ProjectRecord> records, string stage)
    {
        var ids = records.SelectMany(record => record.Stages).Where(held => string.Equals(held.Name, stage, StringComparison.Ordinal)).Select(held => held.Id).ToHashSet(StringComparer.Ordinal);
        return _earlier.SelectMany(version => version.Stages).Where(held => ids.Contains(held.Id)).Select(held => held.Name);
    }

    /// <summary>The project a name means now: its own while anything uses it, otherwise each project that was called that before.</summary>
    private List<string> NowCalled(string project)
    {
        List<string> renamed = _projects.Contains(project) || ProjectRecords.Find(_records, project) is not null ? []
            : [.. _records.Where(record => record.Formerly.Contains(project, StringComparer.Ordinal)).Select(record => record.Name).Distinct(StringComparer.Ordinal)];
        return renamed.Count == 0 ? [project] : renamed;
    }
}
