using System.Globalization;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Agents;

/// <summary>One live item as sentences find it.</summary>
/// <param name="Id">Its UUID as hex, lower-case.</param>
/// <param name="Name">Its name, or null for one not made yet, which no pattern matches.</param>
/// <param name="Tags">Its own tags.</param>
/// <param name="Folders">The UUIDs of the folders it is in as hex, lower-case, the innermost first; none at the top of the vault.</param>
internal sealed record MappedItem(string Id, EntryName? Name, IReadOnlyList<string> Tags, IReadOnlyList<string> Folders)
{
    /// <summary>What it holds that says which projects it is in, or null for one not made yet, which goes where its tags say.</summary>
    internal IdentifiedItem? Held { get; init; }

    /// <summary>Its custom fields and attachments.</summary>
    internal IReadOnlyList<RequestSubject> Subjects { get; init; } = [];
}

/// <summary>A stage an item is or was in.</summary>
/// <param name="Named">Its project's name and its own.</param>
/// <param name="Project">What every ID of the project leads to, or null while the project has none.</param>
/// <param name="Stage">What every ID of the stage leads to, or null while the stage has none.</param>
/// <param name="Membership">What the item is to it.</param>
internal sealed record ItemPlace(KeyStage Named, string? Project, string? Stage, StageMembership Membership);

/// <summary>The open vault's projects, stages, folders and items, which sentences are read against.</summary>
/// <param name="vault">The vault, as <see cref="Home.VaultIdentity.Key"/> names it.</param>
/// <param name="root">Its root group's UUID, which a copy of its file shares.</param>
/// <param name="memberships">What each item is to each project.</param>
/// <param name="items">The live items.</param>
/// <param name="folders">The live folders' UUIDs.</param>
internal sealed class AccessMap(string vault, string root, ProjectMemberships memberships, IEnumerable<MappedItem> items, IReadOnlySet<string> folders)
{
    private readonly ILookup<string, MappedItem> _items = items.ToLookup(item => item.Id, StringComparer.Ordinal);

    internal string Vault { get; } = vault;

    internal static AccessMap Read(Vault vault, string key)
    {
        var (root, items, folders, memberships) = vault.ReadAccessPlaces();
        return new AccessMap(key, root, memberships, items, folders);
    }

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

    /// <summary>What every ID of one project or stage leads to.</summary>
    internal string? KeyOf(string? id) => id is null ? null : memberships.Places.KeyOf(id);

    /// <summary>Finds what each sentence means in this vault now.</summary>
    internal LinkedAccess Follow(AccessSentences sentences)
    {
        if (sentences.Seen.FirstOrDefault(sentence => sentence.Place.InSight) is { } circular)
        {
            throw new ArgumentException($"sentence {circular.Id} says what is seen by what is seen", nameof(sentences));
        }

        KnownVault here = new(Vault, root);
        var isKnown = sentences.Vaults.Contains(here);
        List<string> copyOf = isKnown ? [] : [.. sentences.Vaults.Where(known => string.Equals(known.Root, root, StringComparison.Ordinal)).Select(known => known.Key)];
        List<PlacedSentence> access = [.. sentences.Access.SelectMany(sentence => Place(sentence, copyOf))];
        List<PlacedSentence> seen = [.. sentences.Seen.SelectMany(sentence => Place(sentence, copyOf))];
        var isNoted = isKnown || copyOf.Count > 0;
        var hasChanged = !isNoted
            || !access.Select(placed => placed.Sentence).SequenceEqual(sentences.Access, ReferenceEqualityComparer.Instance)
            || !seen.Select(placed => placed.Sentence).SequenceEqual(sentences.Seen, ReferenceEqualityComparer.Instance);
        var kept = hasChanged
            ? sentences with
            {
                Access = [.. access.Select(placed => (AccessSentence)placed.Sentence)],
                Seen = [.. seen.Select(placed => (SightSentence)placed.Sentence)],
                Vaults = isNoted ? sentences.Vaults : [.. sentences.Vaults, here],
            }
            : sentences;

        return new LinkedAccess(this, kept, hasChanged, access, seen, copyOf);
    }

    /// <summary>The sentences once the person said this vault's file was moved here from another path, so everything written for that path is for this one.</summary>
    internal AccessSentences Moved(AccessSentences sentences, string from)
    {
        return sentences with
        {
            Access = [.. sentences.Access.Select(sentence => (AccessSentence)Here(sentence))],
            Seen = [.. sentences.Seen.Select(sentence => (SightSentence)Here(sentence))],
            Vaults = [.. sentences.Vaults.Where(known => known != new KnownVault(from, root)), new KnownVault(Vault, root)],
        };

        AccessStatement Here(AccessStatement sentence) => string.Equals(sentence.Place.Vault, from, StringComparison.Ordinal) ? sentence with { Place = sentence.Place with { Vault = Vault } } : sentence;
    }

    /// <summary>The sentences once the person said this vault's file is a copy: what asks or refuses in the first holds here too, and no yes does.</summary>
    internal AccessSentences Copied(AccessSentences sentences, IReadOnlyList<string> of)
    {
        return sentences with
        {
            Access = [.. sentences.Access, .. Held(sentences.Access).Cast<AccessSentence>()],
            Seen = [.. sentences.Seen, .. Held(sentences.Seen).Cast<SightSentence>()],
            Vaults = [.. sentences.Vaults, new KnownVault(Vault, root)],
        };

        IEnumerable<AccessStatement> Held(IEnumerable<AccessStatement> from) => from
            .Where(sentence => sentence.Place.Vault is { } key && of.Contains(key, StringComparer.Ordinal) && PlacedSentence.AnswerOf(sentence) != AccessRule.Allow)
            .Select(sentence => sentence with { Id = AccessStatement.NewId(), Place = sentence.Place with { Vault = Vault } });
    }

    /// <summary>The live items with a UUID: one, unless another app copied an item with its UUID.</summary>
    internal IReadOnlyList<MappedItem> Find(string id) => [.. _items[id.ToLowerInvariant()]];

    /// <summary>
    /// Finds what one sentence means in this vault now. One carried over by a name becomes one for each project that has the name, by its
    /// ID, and none for a yes that finds nothing.
    /// </summary>
    /// <param name="sentence">The sentence.</param>
    /// <param name="copyOf">Vaults this one's file was moved or copied from, while the person hasn't said which.</param>
    internal IReadOnlyList<PlacedSentence> Place(AccessStatement sentence, IReadOnlyList<string> copyOf)
    {
        var place = sentence.Place;

        if (!place.IsWhole)
        {
            throw new ArgumentException($"sentence {sentence.Id} has a place whose parts don't go together", nameof(sentence));
        }

        var isYes = PlacedSentence.AnswerOf(sentence) == AccessRule.Allow;

        // Another vault's sentence is kept as it is, and covers nothing here, but for what may be about a copy of that vault.
        if (place.Vault is not null && !string.Equals(place.Vault, Vault, StringComparison.Ordinal) && (isYes || !copyOf.Contains(place.Vault, StringComparer.Ordinal)))
        {
            return [new PlacedSentence(sentence, PlaceState.Found) { IsElsewhere = true }];
        }

        EntryExposure? pattern = null;

        if (place.Pattern is { } glob && !EntryExposure.TryCreate([glob], out pattern, out _))
        {
            return [new PlacedSentence(sentence, PlaceState.Unknown)];
        }

        IReadOnlyList<PlacedSentence> placed = place.Project is not null ? [InProject(sentence, isYes)]
            : place.Names is not null ? ByName(sentence, isYes)
            : place.Folder is not null ? [InFolder(sentence, isYes)]
            : [new PlacedSentence(OnItem(sentence), place.Item is { } item && !_items.Contains(item) ? PlaceState.Missing : PlaceState.Found)];
        return [.. placed.Select(each => each with { Pattern = pattern })];
    }

    /// <summary>A never on a field remembers what else its item holds, so a field that turns up later asks: it may be the same one, renamed in another app.</summary>
    private AccessStatement OnItem(AccessStatement sentence) =>
        sentence is { OtherFields: null, Place: { Field: { } field, Item: { } item } } && PlacedSentence.AnswerOf(sentence) == AccessRule.Block && Find(item) is { Count: > 0 } found
            ? sentence with { OtherFields = found.SelectMany(held => held.Subjects).ToList() is var held && (held.Contains(field) || CredentialFields.IsRequestWord(field.Name)) ? [.. held.Where(other => other != field).Distinct()] : [] }
            : sentence;

    /// <summary>A folder deleted takes a yes with it, and leaves an ask or never on the items that were in it.</summary>
    private PlacedSentence InFolder(AccessStatement sentence, bool isYes)
    {
        var folder = sentence.Place.Folder!;

        if (!folders.Contains(folder))
        {
            return new PlacedSentence(sentence, !isYes && sentence.FolderItems.Count > 0 ? PlaceState.Held : PlaceState.Missing);
        }

        if (isYes)
        {
            return new PlacedSentence(sentence, PlaceState.Found);
        }

        // Those in it now and those in Trash that were, in an order that never changes by itself.
        List<string> covered =
        [
            .. sentence.FolderItems.Where(item => !_items.Contains(item)).Concat(_items.SelectMany(same => same).Where(item => item.Folders.Contains(folder, StringComparer.Ordinal)).Select(item => item.Id))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
        ];
        return new PlacedSentence(covered.SequenceEqual(sentence.FolderItems, StringComparer.Ordinal) ? sentence : sentence with { FolderItems = covered }, PlaceState.Found);
    }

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

        if (live.Project is null)
        {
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
