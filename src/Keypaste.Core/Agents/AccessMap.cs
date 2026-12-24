using Keypaste.Core.Projects;

namespace Keypaste.Core.Agents;

/// <summary>One live item as sentences find it.</summary>
/// <param name="Id">Its UUID as hex, lower-case.</param>
/// <param name="Name">Its name, or null for one not made yet, which no pattern matches.</param>
/// <param name="Tags">Its own tags.</param>
/// <param name="Folders">The UUIDs of the folders it is in as hex, lower-case, the innermost first; none at the top of the vault.</param>
internal sealed record MappedItem(string Id, EntryName? Name, IReadOnlyList<string> Tags, IReadOnlyList<string> Folders);

/// <summary>A project of the vault. One made again under the name of one deleted has other IDs.</summary>
/// <param name="Name">Its name now.</param>
/// <param name="Ids">Its ID, and any other a second copy of the vault gave it before they synced.</param>
/// <param name="Stages">Its stages.</param>
internal sealed record KnownProject(string Name, IReadOnlyList<string> Ids, IReadOnlyList<KnownStage> Stages);

/// <summary>A stage of a project.</summary>
/// <param name="Name">Its name now.</param>
/// <param name="Ids">Its ID, and any other a second copy of the vault gave it before they synced.</param>
internal sealed record KnownStage(string Name, IReadOnlyList<string> Ids);

/// <summary>A stage an item is in, by its name, and the project and stage that is; either is null where the vault gives it no ID.</summary>
internal sealed record ItemPlace(KeyStage Named, KnownProject? Project, KnownStage? Stage);

/// <summary>
/// The open vault's projects, stages, folders and items, which sentences are read against. Projects and stages are told apart by their
/// IDs alone, which <see cref="KnownProjects"/>, <see cref="PlacesOf"/> and <see cref="Taken"/> read, and nothing else does.
/// </summary>
internal sealed class AccessMap
{
    private readonly IReadOnlyList<KnownProject> _projects;
    private readonly ILookup<string, RetiredItem> _taken;
    private readonly HashSet<string> _formerNames;
    private readonly IReadOnlySet<string> _folders;
    private readonly ILookup<string, MappedItem> _items;

    internal AccessMap(string vault, IReadOnlyList<ProjectRecord> records, IEnumerable<MappedItem> items, IReadOnlySet<string> folders)
    {
        ArgumentException.ThrowIfNullOrEmpty(vault);

        Vault = vault;
        _projects = KnownProjects(records);
        _taken = Taken(records);
        _formerNames = records.SelectMany(record => record.Formerly).ToHashSet(StringComparer.Ordinal);
        _folders = folders;
        _items = items.ToLookup(item => item.Id, StringComparer.Ordinal);
    }

    internal string Vault { get; }

    internal static AccessMap Read(Vault vault)
    {
        var (id, items, folders, records) = vault.ReadAccessPlaces();
        return new AccessMap(id, ProjectRecords.Parse(records), items, folders);
    }

    /// <summary>The vault's projects, from their records. A record outlives its project, so its last deletion is part of the ID.</summary>
    private static List<KnownProject> KnownProjects(IReadOnlyList<ProjectRecord> records) =>
    [
        .. records.GroupBy(record => record.Name, StringComparer.Ordinal).Select(same => new KnownProject(
            same.Key,
            [.. same.Select(record => IdAfter(record, record.Life))],
            [.. same.SelectMany(record => record.Stages).GroupBy(stage => stage.Name, StringComparer.Ordinal).Select(stages => new KnownStage(stages.Key, [.. stages.Select(stage => stage.Id)]))])),
    ];

    /// <summary>Each item a deletion took, by the ID of the project it was taken from.</summary>
    private static ILookup<string, RetiredItem> Taken(IReadOnlyList<ProjectRecord> records) =>
        records.SelectMany(record =>
        {
            List<string> deletions = [.. record.Retired.Select(row => row.Deletion).Distinct(StringComparer.Ordinal)];
            return record.Retired.Select(row => (Id: IdAfter(record, deletions.TakeWhile(each => !string.Equals(each, row.Deletion, StringComparison.Ordinal)).LastOrDefault()), Row: row));
        }).ToLookup(taken => taken.Id, taken => taken.Row, StringComparer.Ordinal);

    private static string IdAfter(ProjectRecord record, string? deletion) => deletion is null ? record.Id : $"{record.Id}:{deletion}";

    /// <summary>The stages an item is in, from its tags; one null for none.</summary>
    internal IReadOnlyList<ItemPlace?> PlacesOf(MappedItem item)
    {
        List<ItemPlace?> places =
        [
            .. from tag in item.Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new KeyStage(tag.Project!, tag.Environment!)).Distinct()
               let project = Named(tag.Project)
               select new ItemPlace(tag, project, StageNamed(project, tag.Stage)),
        ];
        return places.Count == 0 ? [null] : places;
    }

    private KnownProject? Named(string? project) => _projects.FirstOrDefault(known => string.Equals(known.Name, project, StringComparison.Ordinal));

    private static KnownStage? StageNamed(KnownProject? project, string? stage) => project?.Stages.FirstOrDefault(known => string.Equals(known.Name, stage, StringComparison.Ordinal));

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
            : place.Project is not null ? InProject(sentence, place, last, isYes)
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
        var link = isThere ? last with { Items = Remembered(last.Items, item => item.Folders.Contains(folder, StringComparer.Ordinal)) } : last;

        return new PlacedSentence(Kept(sentence, link), place, isThere ? PlaceState.Found : HeldBy(link))
        {
            Held = isThere ? [] : link.Items,
        };
    }

    /// <summary>
    /// A sentence is about the project or stage that had the name when it was written, by its ID, until that is deleted. A yes ends then. An
    /// ask or never stays on the items that were in it, and isn't about another project that gets the name.
    /// </summary>
    private PlacedSentence InProject(AccessStatement sentence, AccessPlace place, PlaceLink? last, bool isYes)
    {
        if (isYes && place.Vault is null)
        {
            return new PlacedSentence(sentence, place, PlaceState.Missing);
        }

        var project = last is null ? Named(place.Project) : Linked(last);
        var stage = last is null ? StageNamed(project, place.Stage) : project?.Stages.FirstOrDefault(known => known.Ids.Contains(last.StageId, StringComparer.Ordinal));
        var isFound = last?.IsLost != true && project is not null && (place.Stage is null || stage is not null);

        // One about every vault says nothing of a vault that never had the name.
        if (last is null && !isFound && !isYes)
        {
            return new PlacedSentence(sentence, place, place.Vault is not null || _formerNames.Contains(place.Project!) ? PlaceState.Unknown : PlaceState.Found);
        }

        var link = last ?? new PlaceLink(Vault, place.Project, place.Stage) { ProjectId = project?.Ids[0], StageId = stage?.Ids[0] };

        if (!isFound)
        {
            link = link.IsLost ? link : link with
            {
                IsLost = true,
                Items = isYes ? [] : [.. link.Items.Concat(TakenFrom(link)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            };
            var isKnownGone = project is not null || _taken.Contains(link.ProjectId!) || link.Items.Count > 0;
            return new PlacedSentence(Kept(sentence, link), place with { Project = link.Project, Stage = link.Stage }, isYes ? PlaceState.Ended : isKnownGone ? HeldBy(link) : PlaceState.Unknown)
            {
                Held = link.Items,
                IsLost = true,
            };
        }

        link = link with
        {
            Project = project!.Name,
            Stage = stage?.Name,
            Items = isYes ? [] : Remembered(link.Items, item => PlacesOf(item).Any(at => at?.Project == project && (stage is null || at?.Stage == stage))),
        };
        return new PlacedSentence(Kept(sentence, link), place with { Project = link.Project, Stage = link.Stage }, PlaceState.Found) { Project = project, Stage = stage };
    }

    private static PlaceState HeldBy(PlaceLink link) => link.Items.Count > 0 ? PlaceState.Held : PlaceState.Missing;

    /// <summary>The project a sentence was linked to, by its ID; the one of the name it had, where another app copied its record.</summary>
    private KnownProject? Linked(PlaceLink link)
    {
        List<KnownProject> known = [.. _projects.Where(project => project.Ids.Contains(link.ProjectId, StringComparer.Ordinal))];
        return known.Find(project => string.Equals(project.Name, link.Project, StringComparison.Ordinal)) ?? known.FirstOrDefault();
    }

    /// <summary>What the deletion of a sentence's place took from it, items added since the sentence was last read included.</summary>
    private IEnumerable<string> TakenFrom(PlaceLink link) =>
        _taken[link.ProjectId ?? string.Empty].Where(row => row.Item.Length > 0 && (link.StageId is null || string.Equals(row.Stage, link.StageId, StringComparison.Ordinal))).Select(row => row.Item);

    private AccessStatement Kept(AccessStatement sentence, PlaceLink link)
    {
        var at = sentence.Links.ToList().FindIndex(held => string.Equals(held.Vault, Vault, StringComparison.Ordinal));
        return at < 0 ? sentence with { Links = [.. sentence.Links, link] }
            : sentence.Links[at] == link ? sentence
            : sentence with { Links = [.. sentence.Links.Select((held, index) => index == at ? link : held)] };
    }

    /// <summary>The items an ask or never covers now and those in Trash it covered, in an order that never changes by itself.</summary>
    private List<string> Remembered(IReadOnlyList<string> had, Func<MappedItem, bool> isIn) =>
        [.. had.Where(item => !_items.Contains(item)).Concat(_items.SelectMany(same => same).Where(isIn).Select(item => item.Id)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
}
