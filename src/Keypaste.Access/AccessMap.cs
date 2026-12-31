using System.Globalization;
using Keypaste.Projects;

namespace Keypaste.Access;

/// <summary>One live item as sentences find it.</summary>
/// <param name="Id">Its UUID as hex, lower-case.</param>
/// <param name="Name">Its name, or null for one not made yet, which no pattern matches.</param>
/// <param name="Tags">Its own tags.</param>
/// <param name="Folders">The UUIDs of the folders it is in as hex, lower-case, the innermost first; none at the top of the vault.</param>
internal sealed record MappedItem(string Id, EntryName? Name, IReadOnlyList<string> Tags, IReadOnlyList<string> Folders)
{
    /// <summary>What it holds that says which projects it is in, or null for one not made yet, which goes where its tags say.</summary>
    internal IdentifiedItem? Held { get; init; }

    /// <summary>What it is for; none for one not made yet.</summary>
    internal ItemKind Kind { get; init; }

    /// <summary>Whether it keeps a type this version doesn't know, so it is of no kind outside projects and no wide yes is for it.</summary>
    internal bool IsKindUnknown { get; init; }

    /// <summary>The kind outside projects it is of, but for its private keys and passkeys, or null for a type this version doesn't know.</summary>
    internal OutsideKind? Outside => IsKindUnknown ? null : OutsideKinds.Of(Kind);

    /// <summary>The kind outside projects a value in it is of, or null as <see cref="Outside"/> is.</summary>
    internal OutsideKind? OutsideOf(RuledType kind) => IsKindUnknown ? null : OutsideKinds.IsPrivateKey(kind) ? OutsideKind.PrivateKeys : Outside;

    /// <summary>Its custom fields and attachments.</summary>
    internal IReadOnlyList<RequestSubject> Subjects { get; init; } = [];

    /// <summary>The type that decides each of its custom fields; one it doesn't have counts as a secret.</summary>
    internal IReadOnlyDictionary<RequestSubject, FieldType> Types { get; init; } = new Dictionary<RequestSubject, FieldType>();

    /// <summary>The kind of value something in it is, as a request for it is judged.</summary>
    internal RuledType KindOf(RequestSubject subject) => new(subject.IsAttachment ? FieldType.File
        : Types.TryGetValue(subject, out var held) ? held
        : FieldTypes.OfRequest(subject.Name, Kind, null, isProtected: true));

    /// <summary>The fields each of its values fills in from, such as the password an address names, at any depth; none for one that is only its own text.</summary>
    internal IReadOnlyDictionary<RequestSubject, IReadOnlyList<RequestSubject>> Fills { get; init; } = new Dictionary<RequestSubject, IReadOnlyList<RequestSubject>>();

    /// <summary>The names each custom field had, for those renamed in keypaste.</summary>
    internal IReadOnlyDictionary<RequestSubject, IReadOnlyList<RequestSubject>> Former { get; init; } = new Dictionary<RequestSubject, IReadOnlyList<RequestSubject>>();

    /// <summary>Whether those names are kept in a form this keypaste can't read, so any custom field may be one a sentence names otherwise.</summary>
    internal bool IsFormerUnread { get; init; }
}

/// <summary>One live folder.</summary>
/// <param name="Name">Its path, for a person to read.</param>
/// <param name="Within">The UUIDs of the folders it is in as hex, lower-case, the innermost first.</param>
internal sealed record MappedFolder(string Name, IReadOnlyList<string> Within);

/// <summary>A stage an item is or was in.</summary>
/// <param name="Named">Its project's name and its own.</param>
/// <param name="Project">What every ID of the project leads to, or null while the project has none.</param>
/// <param name="Stage">What every ID of the stage leads to, or null while the stage has none.</param>
/// <param name="Membership">What the item is to it.</param>
internal sealed record ItemPlace(KeyStage Named, string? Project, string? Stage, StageMembership Membership);

/// <summary>Which of the vaults sentences are written for the open one is.</summary>
/// <param name="Id">Its ID, or null until the person says which it is.</param>
/// <param name="MayBe">Those it may be, sharing its path or its root group and not both.</param>
/// <param name="Known">The ID of every vault a sentence can be for.</param>
internal sealed record VaultInUse(string? Id, IReadOnlyList<KnownVault> MayBe, IReadOnlySet<string> Known);

/// <summary>The open vault's projects, stages, folders and items, which sentences are read against.</summary>
/// <param name="here">The vault as it is known if it is new, with its file's path, its root group and an ID of its own.</param>
/// <param name="memberships">What each item is to each project.</param>
/// <param name="items">The live items.</param>
/// <param name="folders">The live folders, by UUID as hex, lower-case.</param>
internal sealed class AccessMap(KnownVault here, ProjectMemberships memberships, IEnumerable<MappedItem> items, IReadOnlyDictionary<string, MappedFolder> folders)
{
    private readonly ILookup<string, MappedItem> _items = items.ToLookup(item => item.Id, StringComparer.Ordinal);

    /// <summary>The live environments, project by project.</summary>
    internal IReadOnlyList<AskedPlace> Places => field ??= PlacesOf(memberships);

    /// <summary>A vault's live environments, project by project.</summary>
    internal static IReadOnlyList<AskedPlace> PlacesOf(ProjectMemberships memberships) =>
    [
        .. (from project in memberships.Places.Projects
            where project.IsLive
            from stage in project.Stages
            where stage.IsLive
            select new AskedPlace(project.Names[0], stage.Names[0], project.Id, stage.Id))
            .OrderBy(place => place.Project, StringComparer.CurrentCultureIgnoreCase).ThenBy(place => place.Environment, StringComparer.CurrentCultureIgnoreCase),
    ];

    /// <summary>The live items.</summary>
    internal IEnumerable<MappedItem> Items => _items.SelectMany(same => same);

    /// <summary>Every stage an item is in or was in.</summary>
    internal IReadOnlyList<ItemPlace> PlacesOf(MappedItem item) => item.Held is { } held
        ? [.. memberships.PlacesOf(held).Select(place => new ItemPlace(new KeyStage(place.Project, place.Stage), KeyOf(place.ProjectId), KeyOf(place.StageId), place.Membership))]
        : [.. item.Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new KeyStage(tag.Project!, tag.Environment!)).Distinct().SelectMany(ToBeIn)];

    /// <summary>The stage a new item's tag puts it in; both of two projects that share the name, until the person says which is meant.</summary>
    private IEnumerable<ItemPlace> ToBeIn(KeyStage named)
    {
        var projects = memberships.IdsOf(named.Project);
        return projects.Count == 0
            ? [new ItemPlace(named, null, null, StageMembership.Member)]
            : projects.Select(project => new ItemPlace(named, KeyOf(project), KeyOf(memberships.StageIdsOf(project, named.Stage) is [var stage, ..] ? stage : null), projects.Count == 1 ? StageMembership.Member : StageMembership.Asks));
    }

    /// <summary>The UUIDs of the folders of a path, the innermost first; for one not made yet, those of the nearest folder it is to be made in.</summary>
    internal IReadOnlyList<string> FoldersNamed(string path)
    {
        IReadOnlyList<string> within = [];

        // The first of each name, as the folder is made: of two of one name, it is made in the first.
        var name = string.Empty;

        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            name = name.Length == 0 ? part : $"{name}/{part}";

            if (folders.FirstOrDefault(each => string.Equals(each.Value.Name, name, StringComparison.Ordinal) && each.Value.Within.SequenceEqual(within, StringComparer.Ordinal)) is not { Key: { } id })
            {
                break;
            }

            within = [id, .. within];
        }

        return within;
    }

    /// <summary>A stage by its project's name and its own, with the IDs they have.</summary>
    internal AskedPlace PlaceNamed(string project, string stage)
    {
        var id = memberships.IdsOf(project) is [var only] ? only : string.Empty;
        return new AskedPlace(project, stage, id, id.Length > 0 && memberships.StageIdsOf(id, stage) is [var own, ..] ? own : string.Empty);
    }

    /// <summary>Whether a place, or its project, was deleted.</summary>
    internal bool IsGone(ItemPlace place) => new[] { place.Project, place.Stage }.Any(id => id is not null && memberships.Places.IsDeleted(id));

    /// <summary>What every ID of one project or stage leads to.</summary>
    internal string? KeyOf(string? id) => id is null ? null : memberships.Places.KeyOf(id);

    /// <summary>
    /// The stages that are production, by what their IDs lead to: those kept so, on record or not, one restored if the deleted one was, and
    /// any named so, now or before a rename, that the person didn't take out. Of two joined into one, either makes it production.
    /// </summary>
    private HashSet<string> Production(IReadOnlyList<KnownStage> kept)
    {
        var places = memberships.Places;
        var own = kept.ToLookup(each => places.KeyOf(each.Id), each => each.IsProduction, StringComparer.Ordinal);
        var restored = kept.Where(each => each.IsProduction).SelectMany(each => places.FollowedStages(places.KeyOf(each.Id))).ToHashSet(StringComparer.Ordinal);
        return [.. own.Where(each => each.Contains(true)).Select(each => each.Key), .. StagesOf(places).Where(stage => own[stage.Key].Any() ? own[stage.Key].Contains(true) : restored.Contains(stage.Key) || stage.Names.Concat(stage.Formerly).Any(EnvProfileNames.IsProtected)).Select(stage => stage.Key)];
    }

    /// <summary>Whether a record holds the stage an ID leads to.</summary>
    internal bool HasStage(string stage) => memberships.Places.HasStage(stage);

    private static IEnumerable<StagePlace> StagesOf(ProjectPlaces places) => places.Projects.SelectMany(project => project.Stages);

    /// <summary>What is kept of which stages are production once the person said it of one.</summary>
    internal IReadOnlyList<KnownStage> Counted(IReadOnlyList<KnownStage> kept, KnownStage stage) =>
        [.. kept.Where(each => !string.Equals(KeyOf(each.Id), KeyOf(stage.Id), StringComparison.Ordinal)), stage];

    /// <summary>Finds what each sentence means in this vault now.</summary>
    internal LinkedAccess Follow(AccessSentences sentences)
    {
        if (sentences.Seen.FirstOrDefault(sentence => sentence.Place.InSight) is { } circular)
        {
            throw new ArgumentException($"sentence {circular.Id} says what is seen by what is seen", nameof(sentences));
        }

        var known = KnownAt(sentences, here.Key, here.Root);
        List<KnownVault> mayBe = known is not null ? [] : [.. sentences.Vaults.Where(each => string.Equals(each.Key, here.Key, StringComparison.Ordinal) || string.Equals(each.Root, here.Root, StringComparison.Ordinal))];
        var met = known is null && mayBe.Count == 0 ? here : null;
        VaultInUse vault = new((known ?? met)?.Id, mayBe, sentences.Vaults.Select(each => each.Id).ToHashSet(StringComparer.Ordinal));
        List<PlacedSentence> access = [.. sentences.Access.SelectMany(sentence => Place(sentence, vault)).Select(placed => mayBe.Count == 0 ? Keeping(placed, vault) : placed)];
        List<PlacedSentence> seen = [.. sentences.Seen.SelectMany(sentence => Place(sentence, vault)).Select(placed => mayBe.Count == 0 ? Keeping(placed, vault) : placed)];

        var production = Production(sentences.Stages);
        var keptStages = sentences.Stages.Select(each => KeyOf(each.Id)!).ToHashSet(StringComparer.Ordinal);
        List<KnownStage> metStages = [.. production.Where(stage => !keptStages.Contains(stage)).Select(stage => new KnownStage(stage, IsProduction: true))];

        // What reads right in a file that may be another vault's says nothing of the vault the sentences are for.
        var hasChanged = mayBe.Count == 0
            && (met is not null || metStages.Count > 0
                || !access.Select(placed => placed.Sentence).SequenceEqual(sentences.Access, ReferenceEqualityComparer.Instance)
                || !seen.Select(placed => placed.Sentence).SequenceEqual(sentences.Seen, ReferenceEqualityComparer.Instance));
        var kept = hasChanged
            ? sentences with
            {
                Access = [.. access.Select(placed => (AccessSentence)placed.Sentence)],
                Seen = [.. seen.Select(placed => (SightSentence)placed.Sentence)],
                Vaults = met is null ? sentences.Vaults : [.. sentences.Vaults, met],
                Stages = [.. sentences.Stages, .. metStages],
            }
            : sentences;

        return new LinkedAccess(this, kept, hasChanged, access, seen, vault, production);
    }

    /// <summary>The vault the rules already know here, before this unlock offers an ID to one they don't.</summary>
    internal static KnownVault? KnownAt(AccessSentences sentences, string key, string root) =>
        sentences.Vaults.FirstOrDefault(known => string.Equals(known.Key, key, StringComparison.Ordinal) && string.Equals(known.Root, root, StringComparison.Ordinal));

    /// <summary>The sentences once the person said this file is one of the vaults they know, so everything written for that one is for this.</summary>
    internal AccessSentences Moved(AccessSentences sentences, string from) => sentences with
    {
        Vaults = [.. sentences.Vaults.Select(known => string.Equals(known.Id, from, StringComparison.Ordinal) ? here with { Id = from } : known)],
    };

    /// <summary>
    /// The sentences once the person said this file is a vault of its own. A copy, which shares the root group, takes along what asks or
    /// refuses in the first and no yes, once where several copies say it; one that merely took another's path takes nothing.
    /// </summary>
    internal AccessSentences Separate(AccessSentences sentences, IReadOnlyList<KnownVault> from)
    {
        // The ID this unlock first proposed may have moved away while this file stayed open.
        var copy = sentences.Vaults.Any(known => string.Equals(known.Id, here.Id, StringComparison.Ordinal))
            ? here with { Id = AccessStatement.NewId() } : here;
        var copied = from.Where(known => string.Equals(known.Root, here.Root, StringComparison.Ordinal)).Select(known => known.Id).ToHashSet(StringComparer.Ordinal);
        return sentences with
        {
            Access = [.. sentences.Access, .. Held(sentences.Access).Cast<AccessSentence>()],
            Seen = [.. sentences.Seen, .. Held(sentences.Seen.Select(sentence => sentence.WithoutChoices())).Cast<SightSentence>()],
            Vaults = [.. sentences.Vaults, copy],
        };

        IEnumerable<AccessStatement> Held(IEnumerable<AccessStatement> held) => held
            .Where(sentence => sentence.Place.Vault is { } vault && copied.Contains(vault) && PlacedSentence.AnswerOf(sentence) != AccessRule.Allow)
            .GroupBy(sentence => sentence with { Id = string.Empty, OtherFields = [], Place = sentence.Place.ById() with { Vault = copy.Id } })
            .Select(same => same.First() with { Id = AccessStatement.NewId(), Place = same.First().Place with { Vault = copy.Id }, OtherFields = [.. same.Select(sentence => sentence.OtherFields.AsEnumerable()).Aggregate((one, other) => one.Intersect(other))] });
    }

    /// <summary>The asks and nevers about a folder or one inside it, which its deletion leaves about nothing, the innermost first.</summary>
    internal IReadOnlyList<PlacedSentence> AboutFolder(string folder, IEnumerable<PlacedSentence> placed) =>
        [.. placed.Where(each => each is { IsElsewhere: false, Place.Folder: { } its } && each.Answer != AccessRule.Allow && folders.TryGetValue(its, out var held) && held.Within.Prepend(its).Contains(folder, StringComparer.Ordinal))
            .OrderByDescending(each => folders[each.Place.Folder!].Within.Count).ThenBy(each => each.Sentence.Id, StringComparer.Ordinal)];

    /// <summary>A sentence as the person says it: an ask or never on a field keeps what else its item holds, so a field that turns up later asks, since it may be the same one, renamed in another app.</summary>
    internal AccessStatement Said(AccessStatement sentence, string? vault) =>
        sentence.Place is { Field: { } field, Item: { } item } && string.Equals(sentence.Place.Vault, vault, StringComparison.Ordinal) && PlacedSentence.AnswerOf(sentence) != AccessRule.Allow
            ? sentence with { OtherFields = Holds(item, field) ? [.. Find(item).SelectMany(held => held.Subjects).Where(other => other != field).Distinct()] : [] }
            : sentence;

    // An ask an earlier keypaste wrote says nothing of the item's other fields; while its own is there, none of them is it renamed.
    private AccessStatement Listing(AccessStatement sentence) =>
        sentence is { OtherFields.Count: 0, Place: { Field: { IsCustom: true } field, Item: { } item } } && PlacedSentence.AnswerOf(sentence) == AccessRule.Ask && Holds(item, field) && Said(sentence, sentence.Place.Vault) is { OtherFields.Count: > 0 } listed
            ? listed : sentence;

    /// <summary>Whether an item has a field; every item has those a request names by its own words.</summary>
    private bool Holds(string item, RequestSubject field) => !field.IsCustom || Find(item).Any(held => held.Subjects.Contains(field));

    /// <summary>The live items with a UUID: one, unless another app copied an item with its UUID.</summary>
    internal IReadOnlyList<MappedItem> Find(string id) => [.. _items[id.ToLowerInvariant()]];

    /// <summary>
    /// Finds what one sentence means in this vault now. One carried over by a name becomes one for each project that has the name, by its
    /// ID, and none for a yes that finds nothing.
    /// </summary>
    /// <param name="sentence">The sentence.</param>
    /// <param name="vault">Which of the vaults sentences are written for this one is.</param>
    internal IReadOnlyList<PlacedSentence> Place(AccessStatement sentence, VaultInUse vault)
    {
        var place = sentence.Place;

        if (!place.IsWhole)
        {
            throw new ArgumentException($"sentence {sentence.Id} has a place whose parts don't go together", nameof(sentence));
        }

        var isYes = PlacedSentence.AnswerOf(sentence) == AccessRule.Allow;

        if (place.Vault is { } its && !string.Equals(its, vault.Id, StringComparison.Ordinal))
        {
            // Another vault's sentence is kept as it is, and covers nothing here, but for what refuses in one this may be.
            if (isYes || (vault.Known.Contains(its) && !vault.MayBe.Any(known => string.Equals(known.Id, its, StringComparison.Ordinal))))
            {
                return [new PlacedSentence(sentence, PlaceState.Found) { IsElsewhere = true }];
            }

            if (!vault.Known.Contains(its))
            {
                return [new PlacedSentence(sentence, PlaceState.Unknown)];
            }
        }

        EntryExposure? pattern = null;

        if (place.Pattern is { } glob && !EntryExposure.TryCreate([glob], out pattern, out _))
        {
            return [new PlacedSentence(sentence, PlaceState.Unknown)];
        }

        if (place.Folder is { } within && folders.TryGetValue(within, out var folder) && !string.Equals(folder.Name, place.FolderName, StringComparison.Ordinal))
        {
            place = place with { FolderName = folder.Name };
            sentence = sentence with { Place = place };
        }

        IReadOnlyList<PlacedSentence> placed = place.Project is not null ? [InProject(sentence, isYes)]
            : place.Names is not null ? ByName(sentence, isYes)
            : [new PlacedSentence(Listing(sentence), StateOf(place, isYes))];
        return [.. placed.Select(each => each with { Pattern = pattern })];
    }

    /// <summary>The choices on a scope or wide yes as they are in this vault now. A deleted project leaves the choice for good.</summary>
    private PlacedSentence Keeping(PlacedSentence placed, VaultInUse vault)
    {
        var sentence = placed.Sentence;
        var choices = sentence switch
        {
            AccessSentence { Answer: AccessRule.Allow, Kept: { } kept } => kept.Places,
            SightSentence scope => scope.Choices,
            _ => [],
        };
        if (placed.IsElsewhere || choices.Count == 0)
        {
            return placed;
        }

        List<PlacedSentence> keeps = [.. choices.SelectMany(place => Place(new SightSentence(sentence.Id, sentence.Who, place, Sight.Shown), vault)).Where(each => !each.Sentence.HasEnded)];
        List<AccessPlace> places = [.. keeps.Select(each => sentence is AccessSentence && !each.IsElsewhere ? each.Place.ById() : each.Place)];
        if (!places.SequenceEqual(choices))
        {
            sentence = sentence switch
            {
                AccessSentence { Kept: { } kept } yes => yes with { Kept = kept with { Places = places } },
                SightSentence scope => scope with { Choices = places },
                _ => sentence,
            };
        }

        return placed with { Keeps = new PlacedSentences(keeps), Sentence = sentence };
    }

    /// <summary>What became of a place that names no project. A folder that is gone says nothing of what was in it, so its ask or never can't be placed.</summary>
    private PlaceState StateOf(AccessPlace place, bool isYes) => place switch
    {
        { Folder: { } folder } when !folders.ContainsKey(folder) => isYes ? PlaceState.Missing : PlaceState.Unknown,
        { Item: { } item } when !_items.Contains(item) => PlaceState.Missing,
        { Item: { } item, Field: { } field } when !Holds(item, field) && (isYes || !Find(item).Any(held => held.Former.Values.Any(names => names.Contains(field)))) => PlaceState.FieldGone,
        _ => PlaceState.Found,
    };

    /// <summary>A sentence about a project or stage by its ID. A yes ends with the ID; an ask or never follows it to what it became, and holds for each item that was in it.</summary>
    private PlacedSentence InProject(AccessStatement sentence, bool isYes)
    {
        var places = memberships.Places;
        var place = sentence.Place;
        var project = places.KeyOf(place.Project!);
        var stage = KeyOf(place.Stage);
        List<(string Project, string? Stage)> reached = [(project, stage), .. isYes ? [] : places.Followed(project, stage)];
        var live = reached.Select(at => (Project: places.Find(at.Project), at.Stage))
            .Select(at => (at.Project, Stage: at.Project?.Stages.FirstOrDefault(each => string.Equals(each.Key, at.Stage, StringComparison.Ordinal)), IsWhole: at.Stage is null))
            .FirstOrDefault(at => at.Project is { IsLive: true } && (at.IsWhole || at.Stage is { IsLive: true }));

        if (live.Project is null || (isYes && sentence.HasEnded))
        {
            // One seen deleted has ended for good, whatever an older file put back in this one's place holds.
            if (isYes && !sentence.HasEnded && (places.IsDeleted(project) || (stage is not null && places.IsDeleted(stage))))
            {
                sentence = sentence with { HasEnded = true };
            }

            var state = isYes ? PlaceState.Ended : memberships.Knows(place.Project!) && (place.Stage is null || memberships.Knows(place.Stage)) ? PlaceState.Held : PlaceState.Unknown;
            return new PlacedSentence(sentence, state) { Reaches = reached };
        }

        ProjectNames names = new(live.Project.Names[0], live.Stage?.Names[0]);
        return new PlacedSentence(names == place.Names ? sentence : sentence with { Place = place with { Names = names } }, PlaceState.Found) { Reaches = reached };
    }

    /// <summary>A sentence carried over from settings that named a project. A never of which nothing is found yet waits by the name, which its items may still spell.</summary>
    private IReadOnlyList<PlacedSentence> ByName(AccessStatement sentence, bool isYes)
    {
        var names = sentence.Place.Names!;
        List<(string Project, string? Stage)> found =
        [
            .. from project in memberships.IdsOf(names.Project)
               from stage in names.Stage is null ? [null] : memberships.StageIdsOf(project, names.Stage).Cast<string?>()
               select (project, stage),
        ];

        if (found.Count > 0)
        {
            return
            [
                .. found.Select((at, index) => InProject(
                    sentence with
                    {
                        Id = index == 0 ? sentence.Id : string.Create(CultureInfo.InvariantCulture, $"{sentence.Id}-{index + 1}"),
                        Place = sentence.Place with { Project = at.Project, Stage = at.Stage, Names = names with { IsExpected = false } },
                    },
                    isYes)),
            ];
        }

        return isYes ? [] : [new PlacedSentence(sentence, names.IsExpected || memberships.Places.Projects.Any(project => project.WasNamed(names.Project)) ? PlaceState.Unknown : PlaceState.Found)];
    }
}
