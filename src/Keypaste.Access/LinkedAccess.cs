using System.Numerics;
using Keypaste.Projects;

namespace Keypaste.Access;

/// <summary>What became of a sentence's place in the open vault.</summary>
public enum PlaceState
{
    /// <summary>It is there, or is another vault's, or waits for a project of a name this vault never had.</summary>
    Found = 0,

    /// <summary>An ask or never whose project or stage is gone: it covers the items that were in it, and no other place under the name.</summary>
    Held = 1,

    /// <summary>An ask or never whose project, stage or folder the vault says nothing of: until the person settles it (<see cref="LinkedAccess.Settled"/>), no request it could be about goes unasked.</summary>
    Unknown = 2,

    /// <summary>The item or folder isn't in the vault, so the sentence covers nothing.</summary>
    Missing = 3,

    /// <summary>The project or stage a yes was given for is gone, and neither another under its name nor the same one restored brings it back.</summary>
    Ended = 4,

    /// <summary>The item is there without the field, which another app may have renamed: a never then has every field it doesn't know ask.</summary>
    FieldGone = 5,
}

/// <summary>A sentence the person should look at.</summary>
/// <param name="Id">The sentence's ID.</param>
/// <param name="State">What became of its place.</param>
public sealed record AccessAttention(string Id, PlaceState State);

/// <summary>A sentence and what became of its place in this vault.</summary>
internal sealed record PlacedSentence(AccessStatement Sentence, PlaceState State)
{
    internal AccessPlace Place => Sentence.Place;

    /// <summary>The place's pattern, read.</summary>
    internal EntryExposure? Pattern { get; init; }

    /// <summary>Each place in the scope or covered by the wide yes, as it is now.</summary>
    internal PlacedSentences Keeps { get; init; } = PlacedSentences.None;

    /// <summary>What every ID of its project and stage leads to, the first its own and the rest, for an ask or never, what they became.</summary>
    internal IReadOnlyList<(string Project, string? Stage)> Reaches { get; init; } = [];

    /// <summary>Whether it is another vault's.</summary>
    internal bool IsElsewhere { get; init; }

    /// <summary>Whether it holds until the person removes it.</summary>
    internal bool IsLasting => Sentence is { End: null } and not AccessSentence { EndsWithRunOf: not null };

    /// <summary>Whether two sentences are for the same asker, place and kind, both the person's or both defaults.</summary>
    internal bool IsSame(PlacedSentence other) => Row == other.Row;

    internal (bool IsDefault, Who Who, RuledType? Kind, AccessPlace Place, bool IsElsewhere) Row => (Sentence.IsDefault, Sentence.Who, Kind, Meant, IsElsewhere);

    /// <summary>
    /// Whether another, for the same asker and kind, is about the very project or stage this one's became once restored. That one had no ID
    /// before, so the other was said later and decides there.
    /// </summary>
    internal bool IsSucceededBy(PlacedSentence later) =>
        Sentence.IsDefault == later.Sentence.IsDefault && Sentence.Who == later.Sentence.Who && Kind == later.Kind
        && later.Reaches is [var now, ..] && (now.Stage is null) == (Place.Stage is null) && Reaches.Skip(1).Contains(now)
        && Place with { Project = null, Stage = null, Names = null } == later.Place with { Project = null, Stage = null, Names = null };

    /// <summary>The place by its IDs, whatever its names were when each sentence was written; this vault, every vault and all that is seen here are one place, everything.</summary>
    private AccessPlace Meant => Reaches is [var own, ..] ? Place with { Project = own.Project, Stage = own.Stage, Names = null }
        : !IsElsewhere && State == PlaceState.Found && !Place.IsPartOfAVault ? AccessPlace.Everywhere
        : Place with { FolderName = null };

    /// <summary>Whether it is about the project or stage an item is in there, or is to be.</summary>
    internal bool IsAt(ItemPlace? at) => at is not null
        && (Reaches.Count > 0
            ? Reaches.Any(reached => string.Equals(reached.Project, at.Project, StringComparison.Ordinal) && (reached.Stage is null || string.Equals(reached.Stage, at.Stage, StringComparison.Ordinal)))
            : Place.Names is { } names && string.Equals(names.Project, at.Named.Project, StringComparison.Ordinal) && (names.Stage is null || string.Equals(names.Stage, at.Named.Stage, StringComparison.Ordinal)));

    internal AccessActions Actions => Sentence is AccessSentence access ? access.Actions : AccessActions.None;

    internal RuledType? Kind => (Sentence as AccessSentence)?.Kind;

    internal AccessRule Answer => AnswerOf(Sentence);

    /// <summary>A sentence's answer; what is seen is weighed alike, from shown to never, though nobody is asked about it.</summary>
    internal static AccessRule AnswerOf(AccessStatement sentence) => sentence switch
    {
        AccessSentence access => access.Answer,
        SightSentence { Sight: Sight.Shown } => AccessRule.Allow,
        SightSentence { Sight: Sight.Never } => AccessRule.Block,
        _ => AccessRule.Ask,
    };
}

/// <summary>The settings that can be about each item, including the places it left or may be in.</summary>
internal sealed class PlacedSentences(IReadOnlyList<PlacedSentence> all)
{
    internal static PlacedSentences None { get; } = new([]);

    internal IReadOnlyList<PlacedSentence> All => all;

    private ILookup<(string? Item, string? Folder, string? Project), PlacedSentence> ByPlace => field ??= all.ToLookup(Key);

    // A restriction whose place is lost can still make any request ask.
    private static (string?, string?, string?) Key(PlacedSentence placed) => placed switch
    {
        { State: PlaceState.Unknown } => default,
        { Place.Item: { } item } => (item, null, null),
        { Place.Folder: { } folder } => (null, folder, null),
        { Reaches: [var at], Place.Stages: not StageKind.None } => (null, null, at.Project),
        _ => default,
    };

    internal IReadOnlyList<PlacedSentence> For(JudgedItem judged)
    {
        if (all.Count == 0 || (ByPlace.Count == 1 && ByPlace.Contains(default)))
        {
            return all;
        }

        List<PlacedSentence> found = [.. ByPlace[default], .. ByPlace[(judged.Item.Id, null, null)]];
        foreach (var folder in judged.Item.Folders)
        {
            found.AddRange(ByPlace[(null, folder, null)]);
        }

        if (judged.In?.Project is { } project)
        {
            found.AddRange(ByPlace[(null, null, project)]);
        }

        if (judged.Doubted.Count > 0)
        {
            foreach (var other in judged.Doubted.Select(place => place.Project).OfType<string>().Distinct(StringComparer.Ordinal).Where(id => id != judged.In?.Project))
            {
                found.AddRange(ByPlace[(null, null, other)]);
            }
        }

        return found;
    }
}

/// <summary>
/// What sentences answer in one open vault. Reading them finds what each means there, so nothing is decided by sentences that weren't
/// followed. Every request gets one answer, and the order the sentences are in never changes it.
/// </summary>
/// <remarks>
/// <para>
/// It is read again after each change to the vault, one synced from another computer included, and <see cref="Sentences"/> is saved each
/// time <see cref="HasChanged"/> is set. Reading keeps only a vault met for the first time, that a stage has a production name, today's name of a project or
/// folder a sentence names and the project's ID, and that a yes has ended, so a missed save makes no answer looser, but for a stage that
/// loses its production name before that was ever kept. Nothing read while <see cref="MayBe"/> is open is kept.
/// </para>
/// <para>A key is judged by the stage it is asked for in, and by every stage it is in when none is named, the strictest answer deciding.
/// A yes needs the item to be a <see cref="StageMembership.Member"/> there. An ask or never also holds for each stage the item may
/// be in, and for each it left unless it is asked for in another it is a member of, as before it left.</para>
/// <para>What the person wrote beats a default. An agent's own sentence beats one for all agents, except a never for all agents that the
/// agent's sentence names neither the place of nor one inside it. A more exact sentence beats a wider one, one with an end sets aside the
/// lasting one it was written over, and of those left the strictest decides, also where two places only overlap. An ask for all agents holds
/// against an agent's own yes that isn't for the same place or one inside it. Each action is decided by itself, so one sentence about two
/// means what two about one each do.</para>
/// <para>A wide yes covers only what it was given for (<see cref="ScopeKept"/>) and what is still seen. All agents' reaches nothing outside
/// projects for an agent with a scope of its own, which takes the place of all agents' whole.</para>
/// <para>No value is read into a conversation while reading is off, whatever else is said. Terminals have no such switch.</para>
/// <para>A yes covers a setup key, private key or passkey only by naming that kind, so one about a one-time code never releases its setup
/// key. A never covers them unnamed. An ask that names none holds back a yes for them, and never lifts a never.</para>
/// <para>An ask or never on a field follows it through each rename in keypaste, also where another field has its old name since; a yes follows none.</para>
/// <para>Where an item's tags and links disagree, only a yes for the item itself goes unasked.</para>
/// </remarks>
public sealed class LinkedAccess : IAccessReader
{
    private readonly AccessMap _map;
    private readonly VaultInUse _vault;
    private readonly PlacedSentences _access;
    private readonly IReadOnlyList<PlacedSentence> _seen;
    private readonly PlacedSentences _scope;
    private readonly IReadOnlySet<string> _production;
    private readonly HashSet<Who> _ownScopes;
    private readonly ILookup<(Who Who, string Id), IReadOnlySet<string>> _projectsOf;

    private ILookup<string, AccessStatement> ById => field ??= Sentences.Access.Concat<AccessStatement>(Sentences.Seen).ToLookup(sentence => sentence.Id, StringComparer.Ordinal);
    private ILookup<(bool, Who, RuledType?, AccessPlace, bool), PlacedSentence> ByRow => field ??= _access.All.ToLookup(placed => placed.Row);
    private ILookup<string, MappedItem> ByTitle => field ??= _map.Items.Where(item => item.Name is not null).ToLookup(item => item.Name!.Title, StringComparer.OrdinalIgnoreCase);

    internal LinkedAccess(AccessMap map, AccessSentences sentences, bool hasChanged, IReadOnlyList<PlacedSentence> access, IReadOnlyList<PlacedSentence> seen, VaultInUse vault, IReadOnlySet<string> production)
    {
        _map = map;
        Sentences = sentences;
        HasChanged = hasChanged;
        _access = new PlacedSentences(access);
        _seen = seen;
        _ownScopes = seen.Where(each => IsScopeOf(each, each.Sentence.Who)).Select(each => each.Sentence.Who).ToHashSet();

        // Each place in a selection competes with a Never at its own width.
        _scope = new PlacedSentences([.. seen.SelectMany(each => each.Keeps.All.Prepend(each))]);
        _vault = vault;
        _production = production;
        _projectsOf = seen.Where(each => !each.IsElsewhere).Select(each => (SightSentence)each.Sentence)
            .SelectMany(scope => scope.ProjectsOf.Select(pair => (scope.Who, pair.Key, pair.Value))).ToLookup(each => (each.Who, each.Key), each => each.Value);
    }

    LinkedAccess IAccessReader.Current => this;

    /// <inheritdoc/>
    public IReadOnlyList<AskedPlace> Places => _map.Places;

    // Read against the vault as it was when this was, so a card says the same however long it is up.
    LinkedAccess IAccessReader.Read(AccessSentences sentences) => _map.Follow(sentences);

    /// <summary>The vault's ID, which <see cref="AccessPlace.Vault"/> names it by, or null until the person says which vault it is (<see cref="MayBe"/>).</summary>
    public string? Vault => _vault.Id;

    /// <summary>
    /// The known vaults this one may be: those whose root group it shares, so its file was moved or copied from theirs, and those whose path it
    /// has, so it replaced theirs. Until the person says, through <see cref="Moved"/> or <see cref="Separate"/>, what asks or refuses in
    /// any of them holds here, nothing goes unasked, and no sentence is written.
    /// </summary>
    public IReadOnlyList<KnownVault> MayBe => _vault.MayBe;

    /// <summary>The sentences once the person said this is a vault they know, wherever its file is now: everything written for that one is for this.</summary>
    /// <param name="from">The <see cref="KnownVault.Id"/> of the one of <see cref="MayBe"/> it is.</param>
    /// <returns>The sentences to save and read again.</returns>
    public AccessSentences Moved(string from) =>
        MayBe.Any(known => string.Equals(known.Id, from, StringComparison.Ordinal)) ? _map.Moved(Sentences, from) : throw new ArgumentException("this vault can't be that one", nameof(from));

    /// <summary>The sentences once the person said this is a vault of its own: a copy takes along what asks or refuses and no yes, and one that only has another's path nothing.</summary>
    /// <returns>The sentences to save and read again.</returns>
    public AccessSentences Separate() => MayBe.Count > 0 ? _map.Separate(Sentences, MayBe) : Sentences;

    /// <summary>The sentences once the person settled one whose place is <see cref="PlaceState.Unknown"/>: about another place, or gone.</summary>
    /// <param name="id">The sentence's ID.</param>
    /// <param name="place">What it is about, or null to remove it.</param>
    /// <returns>The sentences to save and read again.</returns>
    public AccessSentences Settled(string id, AccessPlace? place)
    {
        return Sentences with { Access = [.. Sentences.Access.Select(Settle).OfType<AccessSentence>()], Seen = [.. Sentences.Seen.Select(Settle).OfType<SightSentence>()] };

        AccessStatement? Settle(AccessStatement sentence) =>
            !string.Equals(sentence.Id, id, StringComparison.Ordinal) ? sentence : place is null ? null : _map.Said(sentence with { Place = place }, Vault);
    }

    /// <summary>The sentences to keep, with what reading them found.</summary>
    public AccessSentences Sentences { get; }

    /// <summary>Whether <see cref="Sentences"/> differ from those read, and so are to be saved.</summary>
    public bool HasChanged { get; }

    /// <summary>The sentences the person should look at.</summary>
    public IReadOnlyList<AccessAttention> Attention =>
        [.. _access.All.Concat(_seen).Where(placed => placed.State != PlaceState.Found).Select(placed => new AccessAttention(placed.Sentence.Id, placed.State))];

    /// <summary>
    /// The sentences with one more, in place of the one before for the same asker, action, place and kind, a default for a default. A
    /// lasting ask or never is set aside while one with an end holds and decides again after; a lasting yes is replaced, so nothing goes
    /// unasked past the end. A wide yes is given for what its asker can find now.
    /// </summary>
    /// <param name="sentence">The sentence, with an ID for each project or stage it names.</param>
    /// <returns>The sentences to save and read again.</returns>
    /// <exception cref="InvalidOperationException"><see cref="MayBe"/> is open.</exception>
    public AccessSentences With(AccessSentence sentence)
    {
        ArgumentNullException.ThrowIfNull(sentence);

        sentence = WithinScope(sentence);
        var added = Added(sentence);
        List<AccessSentence> kept = [];

        foreach (var held in _access.All)
        {
            var rest = IsReplaced(held, added) ? held.Actions & ~sentence.Actions : held.Actions;

            if (rest != AccessActions.None)
            {
                kept.Add(rest == held.Actions ? (AccessSentence)held.Sentence : (AccessSentence)held.Sentence with { Actions = rest });
            }
        }

        return Sentences with { Access = [.. kept, .. added.Select(placed => (AccessSentence)placed.Sentence)] };
    }

    // Capture when offered, then intersect with what remains on at save time.
    internal AccessSentence WithinScope(AccessSentence sentence)
    {
        if (sentence is not { Answer: AccessRule.Allow, Who.Kind: not AskerKind.Terminals, Place.IsWide: true } || MayBe.Count > 0)
        {
            return sentence;
        }

        var seen = SeenChoice.Of(this, sentence.Who);
        return sentence with { Kept = sentence.Kept is { } kept ? seen.Narrowed(kept) : seen.Kept(Vault) };
    }

    // A project or reading must be on both when offered and when saved.
    internal bool StillOn(LinkedAccess shown, Who who, AccessPlace place, AccessActions actions)
    {
        if (actions.HasFlag(AccessActions.Read) && (!shown.Reads(who).IsOn || !Reads(who).IsOn))
        {
            return false;
        }

        return place.Project is not { } project || (Had(shown, project) && (ReferenceEquals(this, shown) || Had(this, project)));

        bool Had(LinkedAccess access, string project) => SeenChoice.Of(access, who) is var choice && (choice.AllProjects || choice.Projects.Contains(project));
    }

    // A second window can have answered the same row even where its words have not changed.
    internal bool IsUnchanged(LinkedAccess shown, Who who, AccessPlace place, RuledType? kind, AccessActions actions)
    {
        return ReferenceEquals(this, shown) || (Vault == shown.Vault && Answers(this).SetEquals(Answers(shown)));

        HashSet<(string, AccessActions, AccessRule, AccessEnd?, string?)> Answers(LinkedAccess access)
        {
            var own = access.SaidOf(who, place, kind);
            var shared = who.Kind == AskerKind.Agent ? access.SaidOf(Who.AllAgents, place, kind).Where(said => said.Answer != AccessRule.Allow) : [];
            return own.Concat(shared).Where(said => (said.Actions & actions) != 0)
                .Select(said => (said.Id, said.Actions & actions, said.Answer, said.End, said.EndsWithRunOf)).ToHashSet();
        }
    }

    /// <summary>The sentences with one more about what is seen, in place of the one before for the same asker and place, as <see cref="With(AccessSentence)"/> does.</summary>
    /// <param name="sentence">The sentence.</param>
    /// <returns>The sentences to save and read again.</returns>
    /// <exception cref="InvalidOperationException"><see cref="MayBe"/> is open.</exception>
    public AccessSentences With(SightSentence sentence)
    {
        ArgumentNullException.ThrowIfNull(sentence);

        var added = Added(sentence);
        return Sentences with { Seen = [.. _seen.Where(held => !IsReplaced(held, added)).Concat(added).Select(placed => (SightSentence)placed.Sentence)] };
    }

    private IReadOnlyList<PlacedSentence> Added(AccessStatement sentence) => MayBe.Count == 0
        ? _map.Place(_map.Said(sentence, Vault), _vault)
        : throw Open;

    private static InvalidOperationException Open => new("the person hasn't said which vault this is");

    private static bool IsReplaced(PlacedSentence held, IReadOnlyList<PlacedSentence> added) =>
        added.Any(placed => held.IsSame(placed) && (placed.IsLasting || !held.IsLasting || (held.Answer == AccessRule.Allow && placed is { Answer: AccessRule.Allow, Sentence: AccessSentence })));

    /// <summary>Whether a stage is production (<see cref="AccessSentences.Stages"/>).</summary>
    /// <param name="stage">Any ID the stage has.</param>
    /// <returns>Whether it is.</returns>
    public bool IsProduction(string stage)
    {
        ArgumentNullException.ThrowIfNull(stage);
        return _production.Contains(_map.KeyOf(stage)!);
    }

    /// <summary>The sentences once the person said whether a stage is production. Taking out one that isn't changes nothing, so a production name still makes it one.</summary>
    /// <param name="stage">Any ID the stage has.</param>
    /// <param name="isProduction">Whether it is.</param>
    /// <returns>The sentences to save and read again.</returns>
    public AccessSentences WithProduction(string stage, bool isProduction) => IsProduction(stage) == isProduction
        ? Sentences
        : Sentences with { Stages = _map.Counted(Sentences.Stages, new KnownStage(stage, isProduction)) };

    /// <summary>The sentences that ask or refuse in a folder or one inside it, by ID: before deleting it, the person says whether they stay on its items.</summary>
    /// <param name="folder">The folder's UUID as hex.</param>
    /// <returns>Their IDs; with none there is nothing to ask.</returns>
    public IReadOnlyList<string> HeldByFolder(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        return [.. _map.AboutFolder(folder.ToLowerInvariant(), _access.All.Concat(_seen)).Select(placed => placed.Sentence.Id)];
    }

    /// <summary>
    /// The sentences once a folder is deleted here, from what was read before: each of <see cref="HeldByFolder"/> ends or goes on for every
    /// item it covered. One deleted elsewhere instead leaves them <see cref="PlaceState.Unknown"/>, for the person to settle.
    /// </summary>
    /// <param name="folder">The folder's UUID as hex.</param>
    /// <param name="staysOnItems">Whether they stay on the items.</param>
    /// <returns>The sentences to save once the folder is deleted, and read again.</returns>
    /// <exception cref="InvalidOperationException"><see cref="MayBe"/> is open.</exception>
    public AccessSentences WithoutFolder(string folder, bool staysOnItems)
    {
        ArgumentNullException.ThrowIfNull(folder);

        if (MayBe.Count > 0)
        {
            throw Open;
        }

        folder = folder.ToLowerInvariant();
        return Sentences with { Access = [.. OnItems(_access.All).Cast<AccessSentence>()], Seen = [.. OnItems(_seen).Cast<SightSentence>()] };

        IEnumerable<AccessStatement> OnItems(IReadOnlyList<PlacedSentence> placed)
        {
            var held = _map.AboutFolder(folder, placed);
            List<PlacedSentence> kept = [.. placed.Where(each => !held.Contains(each))];

            foreach (var each in staysOnItems ? held : [])
            {
                foreach (var item in _map.Items.Where(item => item.Folders.Contains(each.Place.Folder!, StringComparer.Ordinal) && (each.Place.Item is null || string.Equals(each.Place.Item, item.Id, StringComparison.Ordinal)) && IsOutside(each.Place.Outside, item)))
                {
                    if (OnItem(placed, each, item) is { } moved && !kept.Exists(other => other.IsLasting && other.Actions == moved.Actions && other.IsSame(moved)))
                    {
                        kept.Add(moved);
                    }
                }
            }

            return kept.Select(each => each.Sentence);
        }
    }

    // One about private keys is held to for the whole item, since what is left of it names no field.
    private bool IsOutside(OutsideKind? kind, MappedItem item) => kind is null
        || (!StagesOf(item.Id).Any() && (item.Outside == kind || (kind == OutsideKind.PrivateKeys && !item.IsKindUnknown && item.Subjects.Any(subject => OutsideKinds.IsPrivateKey(item.KindOf(subject))))));

    /// <summary>
    /// A folder's sentence as one for an item in it, or null where nothing is left of it. A sentence about an item gives way to less, so
    /// an ask goes on only for the actions no never refuses.
    /// </summary>
    private PlacedSentence? OnItem(IReadOnlyList<PlacedSentence> sentences, PlacedSentence held, MappedItem item)
    {
        var sentence = held.Sentence with { Id = AccessStatement.NewId(), Place = held.Place with { Folder = null, FolderName = null, Outside = null, Item = item.Id } };
        List<AccessActions> left = [.. Enum.GetValues<AccessActions>().Where(IsLeft)];
        return left.Count == 0 ? null
            : new PlacedSentence(_map.Said(sentence is AccessSentence access ? access with { Actions = left.Aggregate((one, other) => one | other) } : sentence, Vault), PlaceState.Found);

        bool IsLeft(AccessActions action) =>
            (held.Sentence is AccessSentence ? BitOperations.IsPow2((int)action) && (held.Actions & action) == action : action == AccessActions.None)
            && (held.Answer == AccessRule.Block || !Judged([item], null).Any(judged => IsRefused(judged, action)));

        bool IsRefused(JudgedItem judged, AccessActions action)
        {
            var kind = held.Kind ?? new RuledType(FieldType.Text);
            Case asked = new(new AccessRequest(this, held.Sentence.Who, AccessActions.Read, [judged], held.Place.Field ?? RequestSubject.OfField("password"), kind), kind, judged, DateTimeOffset.MinValue);
            return sentences.Any(never => never.Answer == AccessRule.Block && (never.Kind is null || never.Kind == held.Kind) && Covers(never, asked, action) && !Outweighs(held, never, asked));
        }
    }

    /// <summary>A request for one field of a live item.</summary>
    /// <param name="who">Who asks: an agent, or terminals.</param>
    /// <param name="action">The one thing asked for.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The field.</param>
    /// <param name="kind">The kind of value it holds.</param>
    /// <param name="askedIn">The stage it is asked for in, or null when none was named.</param>
    /// <param name="isNotSecret">Whether the person marked the value "not secret".</param>
    /// <returns>The request, or null when no live item has the UUID.</returns>
    /// <exception cref="ArgumentException">It isn't about one action.</exception>
    public AccessRequest? Request(Who who, AccessActions action, string item, RequestSubject field, RuledType kind, KeyStage? askedIn = null, bool isNotSecret = false)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _map.Find(item) is { Count: > 0 } found ? new AccessRequest(this, who, action, Judged(found, askedIn), field, kind) { IsNotSecret = isNotSecret } : null;
    }

    /// <summary>All agents, then each agent something is set for.</summary>
    internal IEnumerable<Who> Askers => Sentences.Access.Select(sentence => sentence.Who).Where(who => who.Kind == AskerKind.Agent)
        .Distinct().OrderBy(who => who.Name, StringComparer.Ordinal).Prepend(Who.AllAgents);

    /// <summary>Each stage a live item is in, by its UUID as hex.</summary>
    internal IEnumerable<KeyStage> StagesOf(string item) =>
        _map.Find(item).SelectMany(_map.PlacesOf).Where(place => place.Membership == StageMembership.Member).Select(place => place.Named).Distinct();

    /// <summary>The UUIDs of a folder's live items that are in a project, those in folders inside it included.</summary>
    /// <param name="folder">Its UUID as hex.</param>
    internal IEnumerable<string> InProjectsOf(string folder) =>
        _map.Items.Where(item => item.Name is not null && item.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase) && StagesOf(item.Id).Any()).Select(item => item.Id);

    /// <summary>Whether another live item has a title in the same environment, or anywhere where none is given.</summary>
    /// <param name="name">The item.</param>
    /// <param name="item">Its UUID as hex, or null for one not made yet.</param>
    /// <param name="place">The environment a line says it is in, or null.</param>
    internal bool HasNamesake(EntryName name, string? item, KeyStage? place = null) => ByTitle[name.Title].Any(other =>
        !string.Equals(other.Id, item, StringComparison.OrdinalIgnoreCase)
        && (place is null || StagesOf(other.Id).Contains(place)));

    /// <summary>The projects a live item is in where the folder it is kept in is another project's, which are said in place of that folder; null elsewhere.</summary>
    /// <param name="item">Its UUID as hex.</param>
    /// <param name="folder">The folder's path.</param>
    internal string? ProjectsNotOfFolder(string item, string folder) =>
        StagesOf(item).Select(stage => stage.Project).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } projects && EnvConvention.IsInAnothersFolder(folder, projects)
            ? string.Join(" and ", projects)
            : null;

    /// <summary>The folder that tells a live item from another of its title, or its project where that folder is another's; empty at the top of the vault, null where its title alone does.</summary>
    /// <param name="item">Its UUID as hex.</param>
    public string? FolderToTellApart(string item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _map.Find(item) is [{ Name: { } name }, ..] && HasNamesake(name, item) ? ProjectsNotOfFolder(item, name.GroupPath) ?? name.GroupPath : null;
    }

    /// <summary>A live item's attachments, by its UUID as hex.</summary>
    internal IEnumerable<RequestSubject> AttachmentsOf(string item) => _map.Find(item).SelectMany(held => held.Subjects).Where(subject => subject.IsAttachment);

    /// <summary>A request for one field of a live item as it would be once the item is out of some stages; null when no live item has the UUID.</summary>
    internal AccessRequest? RequestWithout(Who who, AccessActions action, string item, RequestSubject field, RuledType kind, IReadOnlySet<KeyStage> left) =>
        _map.Find(item) is { Count: > 0 } found ? new AccessRequest(this, who, action, Judged(found, null, left), field, kind) : null;

    /// <summary>The items an agent's request for a name is about: the one of its UUID, every one of its path, or one to be made there.</summary>
    internal IReadOnlyList<MappedItem> Named(EntryName name, IEnumerable<string> tags) =>
        (name.Uuid is { } item ? _map.Find(item) : [.. _map.Items.Where(held => held.Name is { } known && known.Equals(name))]) is { Count: > 0 } found
            ? found
            : [new MappedItem(string.Empty, null, [.. tags], _map.FoldersNamed(name.GroupPath))];

    internal AccessRequest RequestFor(Who who, AccessActions action, MappedItem item, RequestSubject field, RuledType kind) =>
        new(this, who, action, Judged([item], null), field, kind);

    /// <summary>The UUIDs of the folders an item at a path is to be in, as <see cref="RequestForNewItem"/> takes them.</summary>
    internal IReadOnlyList<string> FoldersNamed(string path) => _map.FoldersNamed(path);

    /// <summary>The environment a project's and a stage's names lead to; one without an ID yet has none until a yes is kept for it.</summary>
    internal AskedPlace PlaceNamed(string project, string stage) => _map.PlaceNamed(project, stage);

    /// <summary>The sentence with an ID, or null.</summary>
    internal AccessStatement? Sentence(string? id) => id is null ? null : ById[id].FirstOrDefault();

    /// <summary>A request about an item that isn't made yet.</summary>
    /// <param name="who">Who asks: an agent, or terminals.</param>
    /// <param name="action">The one thing asked for.</param>
    /// <param name="field">The field.</param>
    /// <param name="kind">The kind of value it is to hold.</param>
    /// <param name="tags">The tags it is to be made with.</param>
    /// <param name="folders">The UUIDs of the folders it is to be made in as hex, the innermost first.</param>
    /// <returns>The request.</returns>
    /// <exception cref="ArgumentException">It isn't about one action.</exception>
    public AccessRequest RequestForNewItem(Who who, AccessActions action, RequestSubject field, RuledType kind, IReadOnlyList<string> tags, IReadOnlyList<string> folders)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(folders);
        return new AccessRequest(this, who, action, Judged([new MappedItem(string.Empty, null, tags, [.. folders.Select(folder => folder.ToLowerInvariant())])], null), field, kind);
    }

    /// <summary>What a row of a page is about whatever is done there, placed in this vault as a sentence about it would be.</summary>
    internal IReadOnlyList<PlacedSentence> Placed(Who who, AccessPlace place, RuledType? kind) =>
        _map.Place(_map.Said(new AccessSentence("row", who, AgentAccessTree.Every, place, kind, AccessRule.Ask), Vault), _vault);

    /// <summary>Whether a request is about what a row is, whatever the asker sees of it.</summary>
    internal bool IsAbout(PlacedSentence row, AccessRequest request) => request.JudgedIn.Any(judged => Covers(row, CaseOf(request, judged), request.Action));

    private static Case CaseOf(AccessRequest request, JudgedItem judged) => new(request, request.Kind, judged, DateTimeOffset.MinValue, IsShown: true);

    /// <summary>Whether values may be put into a conversation of an asker's: by its own setting where it has one, or else all agents'; they may not where nothing is said.</summary>
    /// <param name="who">The agent, or terminals, for which there is no such setting.</param>
    /// <returns>Whether they may, and the deciding sentence's ID.</returns>
    public (bool IsOn, string? By) Reads(Who who)
    {
        ArgumentNullException.ThrowIfNull(who);

        if (who.Kind == AskerKind.Terminals)
        {
            return (true, null);
        }

        var said = Sentences.Reading.Where(sentence => sentence.Who == who).ToList();
        said = said.Count == 0 ? [.. Sentences.Reading.Where(sentence => sentence.Who == Who.AllAgents)] : said;
        return (said.Count > 0 && said.TrueForAll(sentence => sentence.IsOn), said.OrderBy(sentence => sentence.IsOn).ThenBy(sentence => sentence.Id, StringComparer.Ordinal).FirstOrDefault()?.Id);
    }

    /// <summary>Each switch of an agent's Scope that is off though nobody said so of it, for the agent or for all agents where it goes by theirs.</summary>
    /// <param name="who">The agent.</param>
    /// <returns>The switches, in the order they are shown, apart from the projects, which are chosen one by one.</returns>
    public IReadOnlyList<ScopeKind> OffUnanswered(Who who)
    {
        ArgumentNullException.ThrowIfNull(who);

        var seen = SeenChoice.Of(this, who);
        return
        [
            .. OutsideKinds.All.Where(kind => !seen.Outside.Contains(kind) && !seen.KeptOff.Contains(kind)).Select(OutsideKinds.SwitchOf),
            .. Reads(who) is { IsOn: false, By: null } ? [ScopeKind.ReadValues] : (IEnumerable<ScopeKind>)[],
        ];
    }

    /// <summary>Whether a switch of an agent's Scope other than the projects' is off.</summary>
    internal bool IsOff(Who who, ScopeKind kind) => OutsideKinds.OfSwitch(kind) is { } outside ? !SeenChoice.Of(this, who).Outside.Contains(outside) : !Reads(who).IsOn;

    /// <summary>Whether an agent has a scope of its own, which takes the place of all agents' whole. Whether it reads values is no part of it.</summary>
    /// <param name="who">The agent.</param>
    /// <returns>Whether it does.</returns>
    public bool HasOwnScope(Who who)
    {
        ArgumentNullException.ThrowIfNull(who);
        return _ownScopes.Contains(who);
    }

    /// <summary>Whether reading values into its conversation is set for an agent alone.</summary>
    /// <param name="who">The agent.</param>
    /// <returns>Whether it is.</returns>
    public bool HasOwnReading(Who who)
    {
        ArgumentNullException.ThrowIfNull(who);
        return who.Kind == AskerKind.Agent && Sentences.Reading.Any(sentence => sentence.Who == who);
    }

    /// <summary>The live items with a UUID: one, unless another app copied an item with its UUID.</summary>
    internal IReadOnlyList<MappedItem> Find(string item) => _map.Find(item);

    /// <summary>The live items a sentence can be about, keypaste's own records apart.</summary>
    internal IEnumerable<MappedItem> Items => _map.Items.Where(item => item.Name is { } name && !ReservedGroups.IsReserved(name.GroupPath));

    /// <summary>What is said for one asker of the very place and kind a row is about.</summary>
    internal IReadOnlyList<AccessSentence> SaidOf(Who who, AccessPlace place, RuledType? kind)
    {
        var rows = Placed(who, place, kind);
        return [.. rows.SelectMany(row => ByRow[row.Row]).Select(held => (AccessSentence)held.Sentence)];
    }

    // A wall the person put up hides what it names and says nothing of the rest.
    private static bool IsScopeOf(PlacedSentence placed, Who who) =>
        who.Kind == AskerKind.Agent && placed is { IsElsewhere: false, Sentence: SightSentence { IsDefault: false, Sight: not Sight.Never, IsKeptOff: false } } && placed.Sentence.Who == who;

    /// <summary>Each item in the stage asked for, or in every stage it is in when none was named or it isn't in that one.</summary>
    /// <param name="items">The items.</param>
    /// <param name="askedIn">The stage, or null.</param>
    /// <param name="left">Stages it is judged as being out of.</param>
    private IReadOnlyList<JudgedItem> Judged(IReadOnlyList<MappedItem> items, KeyStage? askedIn, IReadOnlySet<KeyStage>? left = null)
    {
        return [.. items.SelectMany(Of)];

        IEnumerable<JudgedItem> Of(MappedItem item)
        {
            IReadOnlyList<ItemPlace> places = left is null ? _map.PlacesOf(item) : [.. _map.PlacesOf(item).Where(place => !left.Contains(place.Named))];

            // A tag that surely means one of two projects sharing its name leaves the other only as a place the item may be in.
            List<ItemPlace> held = [.. places.Where(place => place.Membership is StageMembership.Member or StageMembership.Asks)
                .GroupBy(place => place.Named).SelectMany(same => same.Any(place => place.Membership == StageMembership.Member) ? same.Where(place => place.Membership == StageMembership.Member) : same)];

            // One that was deleted holds no item that is in another, though its tag may have been put on again; what it refused still does.
            if (held.Exists(place => place.Membership == StageMembership.Member))
            {
                held.RemoveAll(place => place.Membership == StageMembership.Asks && _map.IsGone(place));
            }

            List<ItemPlace> asked = [.. held.Where(place => place.Named == askedIn)];
            var judged = asked.Count > 0 ? asked : held;
            var isCertain = asked.Count > 0 && asked.TrueForAll(place => place.Membership == StageMembership.Member);
            List<ItemPlace> doubted = [.. places.Where(place => place.Membership == StageMembership.Asks || (place.Membership == StageMembership.Left && !isCertain))];
            return judged.Count > 0 ? judged.Select(place => new JudgedItem(item, place, doubted)) : [new JudgedItem(item, null, doubted)];
        }
    }

    // A Never is said before that reading is off, which a command may still ask past.
    internal AccessDecision Decide(AccessRequest request, DateTimeOffset now)
    {
        var decided = Strictest(Steps(request).SelectMany(step => step.JudgedIn.Select(judged => DecideIn(new Case(step, step.Kind, judged, now)) with { FilledIn = ReferenceEquals(step, request) ? null : step.Field })));
        return request.Action == AccessActions.Read && decided is not { Answer: AccessRule.Block, By: not null } && Reads(request.Who) is { IsOn: false, By: var off }
            ? new AccessDecision(AccessRule.Block, off) { IsReadingOff = true }
            : decided;
    }

    // A value that fills in others of its item gives those too, so it is decided for each as if that were asked for.
    private IEnumerable<AccessRequest> Steps(AccessRequest request) =>
        (request.Action & (AccessActions.Read | AccessActions.Commands | AccessActions.WebRequests)) == 0 ? [request]
            : request.JudgedIn.SelectMany(judged => judged.Item.Fills.GetValueOrDefault(request.Field, []).Select(field => (Field: field, Kind: judged.Item.KindOf(field)))).Distinct()
                .Select(filled => new AccessRequest(this, request.Who, request.Action, request.JudgedIn, filled.Field, filled.Kind)).Prepend(request);

    internal (Sight Sight, string? By) Sees(AccessRequest request, DateTimeOffset now) =>
        Steps(request).Select(step => SeesOne(step, now)).OrderBy(seen => seen.Sight switch { Sight.Never => 0, Sight.Unlisted => 1, _ => 2 }).First();

    private (Sight Sight, string? By) SeesOne(AccessRequest request, DateTimeOffset now)
    {
        var most = request.JudgedIn.Select(judged => SeenIn(new Case(request, request.Kind, judged, now))).OrderBy(seen => DecidedRule.Strictness(seen.Answer)).ThenBy(seen => seen.By, StringComparer.Ordinal).First();
        return (most.Answer switch { AccessRule.Allow => Sight.Shown, AccessRule.Block => Sight.Never, _ => Sight.Unlisted }, most.By);
    }

    /// <summary>What refuses a request in every stage it is judged in, which hides what it is about; null where nothing does.</summary>
    internal AccessDecision? RefusalOf(AccessRequest request, DateTimeOffset now) => Steps(request)
        .Select(step => step.JudgedIn.Select(judged => DecideIn(new Case(step, step.Kind, judged, now)) with { FilledIn = ReferenceEquals(step, request) ? null : step.Field }).ToList())
        .Where(each => each.TrueForAll(decision => decision.Answer == AccessRule.Block)).Select(Strictest).FirstOrDefault();

    internal static AccessDecision Strictest(IEnumerable<AccessDecision> decisions) =>
        decisions.OrderByDescending(decision => DecidedRule.Strictness(decision.Answer)).ThenBy(decision => decision.By, StringComparer.Ordinal).FirstOrDefault()
        ?? new AccessDecision(AccessRule.Block, null);

    /// <summary>A request in one of the stages it is judged in.</summary>
    /// <param name="Request">The request.</param>
    /// <param name="Kind">The kind.</param>
    /// <param name="Judged">The item and where.</param>
    /// <param name="Now">The time.</param>
    /// <param name="IsShown">Whether the asker sees it there.</param>
    private sealed record Case(AccessRequest Request, RuledType Kind, JudgedItem Judged, DateTimeOffset Now, bool IsShown = false)
    {
        internal MappedItem Item => Judged.Item;

        internal ItemPlace? In => Judged.In;

        /// <summary>Whether what is asked for is a private key or a passkey, also where who sees it is asked, which names no kind.</summary>
        internal bool IsPrivateKey => OutsideKinds.IsPrivateKey(Request.Kind);

        /// <summary>The kind outside projects it is of.</summary>
        internal OutsideKind? Outside => Item.OutsideOf(Request.Kind);
    }

    /// <summary>
    /// Whether an asker finds an item through the project of an environment: by that being on, or, for an item in no other project, by having been
    /// shown the item or a folder it is in. An item in two projects is named and used only through those that are on.
    /// </summary>
    /// <param name="who">The asker.</param>
    /// <param name="item">An item there.</param>
    /// <param name="field">What of it.</param>
    /// <param name="stage">The environment.</param>
    /// <param name="now">The time.</param>
    internal bool FindsThrough(Who who, MappedItem item, RequestSubject field, KeyStage stage, DateTimeOffset now)
    {
        List<JudgedItem> there = [.. Judged([item], stage).Where(judged => judged.In?.Named == stage)];

        // One that isn't in it is judged by what one added there would be.
        IReadOnlyList<JudgedItem> judged = there.Count > 0 ? there : Judged([new MappedItem(string.Empty, null, new AskedPlace(stage.Project, stage.Stage, string.Empty, string.Empty).Tags, [])], stage);
        AccessRequest request = new(this, who, AccessActions.Commands, judged, field, new RuledType(FieldType.Text));
        var isElsewhere = _map.PlacesOf(item).Any(place => !string.Equals(place.Named.Project, stage.Project, StringComparison.Ordinal));
        return judged.All(each => SeenIn(new Case(request, request.Kind, each, now), byProjectOnly: isElsewhere).Answer == AccessRule.Allow);
    }

    private AccessDecision SeenIn(Case asked, bool byProjectOnly = false)
    {
        var seen = _scope.For(asked.Judged);
        return SeenIn(asked, byProjectOnly ? [.. seen.Where(placed => placed.Answer != AccessRule.Allow || (placed.Place.Item is null && placed.Place.Folder is null))] : seen);
    }

    private AccessDecision SeenIn(Case asked, IReadOnlyList<PlacedSentence> seen)
    {
        // None names a kind, and any kind that must be named would hide what is shown.
        asked = asked with { Kind = new RuledType(FieldType.Text) };
        var who = asked.Request.Who;
        var scope = HasOwnScope(who) ? [.. seen.Where(placed => IsScopeOf(placed, who) || placed.Answer == AccessRule.Block)] : seen;
        scope = WithoutKeptOff(scope, asked);
        return UnlessLost(scope, Weighed(scope, asked, AccessActions.None) ?? new AccessDecision(AccessRule.Ask, null), asked, AccessActions.None, YesesOn(scope, asked, AccessActions.None));
    }

    // A switch the agent's own answer keeps off takes only what that switch of all agents shows, never what they picked.
    private static IReadOnlyList<PlacedSentence> WithoutKeptOff(IReadOnlyList<PlacedSentence> scope, Case asked)
    {
        if (!scope.Any(IsKeptOff))
        {
            return scope;
        }

        var isOff = asked.In is null && scope.Any(placed => IsKeptOff(placed) && placed is { IsElsewhere: false, Sentence.Who.Kind: AskerKind.Agent } && placed.Sentence.Who == asked.Request.Who && placed.Place.Outside == asked.Outside);
        return [.. scope.Where(placed => !IsKeptOff(placed) && !(isOff && IsOfTheSwitch(placed)))];

        static bool IsKeptOff(PlacedSentence placed) => placed.Sentence is SightSentence { IsKeptOff: true };

        bool IsOfTheSwitch(PlacedSentence placed) => placed is { Answer: AccessRule.Allow, Sentence.Who.Kind: AskerKind.AllAgents, Place.Folder: null }
            && (placed.Place.Outside == asked.Outside || !placed.Place.IsPartOfAVault);
    }

    private AccessDecision DecideIn(Case asked)
    {
        var scope = _scope.For(asked.Judged);
        var seen = SeenIn(asked, scope);

        if (seen.Answer == AccessRule.Block)
        {
            return seen;
        }

        // A never about what is seen refuses every action, so one that can't be found leaves no yes either.
        asked = asked with { IsShown = seen.Answer == AccessRule.Allow };
        var answers = _access.For(asked.Judged);
        return UnlessLost(scope, Answered(answers, asked, asked.Request.Action), asked with { Kind = new RuledType(FieldType.Text) }, AccessActions.None, YesesOn(answers, asked, asked.Request.Action), neversOnly: true);
    }

    private AccessDecision Answered(IReadOnlyList<PlacedSentence> answers, Case asked, AccessActions action)
    {
        var decided = action == AccessActions.Make && FollowsUse(answers, asked) is { } followed
            ? followed
            : Weighed(answers, asked, action) ?? new AccessDecision(AccessRule.Block, null);

        if (IsAnsweredByMark(asked, action, decided))
        {
            decided = new AccessDecision(AccessRule.Allow, null);
        }

        return UnlessLost(answers, decided, asked, action, YesesOn(answers, asked, action));
    }

    /// <summary>
    /// Whether a mark "not secret" answers what would be asked. As a yes at the level of a default it gives way to every ask and never the
    /// person set, and to a sentence that can't be told to be about it or not.
    /// </summary>
    private bool IsAnsweredByMark(Case asked, AccessActions action, AccessDecision decided) =>
        asked.Request.IsNotSecret && action == AccessActions.Read && decided.Answer == AccessRule.Ask && Sentence(decided.By) is { IsDefault: true };

    /// <summary>
    /// The answer for using the stage's keys, which making one there takes unless a sentence about making says otherwise. What all agents
    /// may make gives nothing to an agent whose own sentences are about using, and still holds it back.
    /// </summary>
    private AccessDecision? FollowsUse(IReadOnlyList<PlacedSentence> answers, Case asked)
    {
        var making = Weighed(answers, asked, AccessActions.Make);
        var isOwnMake = answers.Any(placed => IsAgents(placed) && Covers(placed, asked, AccessActions.Make));
        var isOwnUse = answers.Any(placed => IsAgents(placed) && (Covers(placed, asked, AccessActions.Commands) || Covers(placed, asked, AccessActions.WebRequests)));

        if (making is not null && (isOwnMake || !isOwnUse))
        {
            return null;
        }

        IEnumerable<AccessDecision> used = [Answered(answers, asked, AccessActions.Commands), Answered(answers, asked, AccessActions.WebRequests)];
        return Strictest(making is { Answer: not AccessRule.Allow } ? used.Append(making) : used);

        static bool IsAgents(PlacedSentence placed) => placed.Sentence is { Who.Kind: AskerKind.Agent, IsDefault: false };
    }

    /// <summary>
    /// A yes, or an ask in its place where a sentence that could forbid it can't be told to be about it or not, where the item may not be in
    /// the stage it is asked for in, and in a vault that may be a copy.
    /// </summary>
    private AccessDecision UnlessLost(IReadOnlyList<PlacedSentence> sentences, AccessDecision decided, Case asked, AccessActions action, List<PlacedSentence> onItem, bool neversOnly = false)
    {
        if (decided.Answer != AccessRule.Allow)
        {
            return decided;
        }

        // The person who named the very field said which it is, for whom they said it.
        var isNamed = onItem.Exists(placed => placed.Place.Field is not null);
        List<PlacedSentence> covering = [.. sentences.Where(placed => placed.Sentence is AccessSentence { SetsAside.Count: > 0 } && Covers(placed, asked, action))];
        var unsure = sentences.Where(placed => !IsSetAside(placed, covering) && ((placed.State == PlaceState.Unknown && !GivesWay(placed)) || ((!isNamed || asked.Item.IsFormerUnread) && MayBeRenamed(placed, asked))) && (neversOnly ? placed.Answer == AccessRule.Block : placed.Answer != AccessRule.Allow) && IsAbout(placed, asked, action))
            .MinBy(placed => placed.Sentence.Id, StringComparer.Ordinal);
        var isDoubted = action != AccessActions.None
            && (MayBe.Count > 0 || (asked.In is { Membership: not StageMembership.Member } && onItem.Count == 0));
        return unsure is not null || isDoubted ? new AccessDecision(AccessRule.Ask, unsure?.Sentence.Id) : decided;

        // One about a folder that is gone gives way to a yes for the item as it did while the folder was there.
        bool GivesWay(PlacedSentence lost) =>
            lost.Place is { Folder: not null, Vault: { } vault } && _vault.Known.Contains(vault)
            && YesesOn(sentences, asked, action).Exists(yes => Outweighs(yes, lost, asked));
    }

    /// <summary>The yeses that cover a request by naming its item, or its field.</summary>
    private List<PlacedSentence> YesesOn(IReadOnlyList<PlacedSentence> sentences, Case asked, AccessActions action) =>
        [.. sentences.Where(placed => placed.Answer == AccessRule.Allow && placed.Place.Item is not null && Covers(placed, asked, action))];

    /// <summary>
    /// Whether a sentence is an ask or never on another field of the item, which held none of the name asked for when it was said, or on
    /// any other while the names its fields had can't be read.
    /// </summary>
    private static bool MayBeRenamed(PlacedSentence placed, Case asked) =>
        placed is { IsElsewhere: false, Place: { Field: { } field, Item: { } item } } && placed.Answer != AccessRule.Allow
        && string.Equals(item, asked.Item.Id, StringComparison.Ordinal)
        && asked.Request.Field != field && asked.Request.Field.IsCustom && (asked.Item.IsFormerUnread || !placed.Sentence.OtherFields.Contains(asked.Request.Field));

    /// <summary>What the sentences covering a request come to, or null when none does.</summary>
    private AccessDecision? Weighed(IReadOnlyList<PlacedSentence> sentences, Case asked, AccessActions action)
    {
        List<PlacedSentence> covering = [.. sentences.Where(placed => Covers(placed, asked, action))];
        List<PlacedSentence> named = asked.Kind.NamedOnly ? [.. covering.Where(placed => placed.Kind is not null || placed.Answer != AccessRule.Ask || placed.Sentence.IsDefault)] : covering;
        return WeighedOnce(covering, asked) is not { } decided ? null
            : named.Count < covering.Count && WeighedOnce(named, asked) is { } without ? Strictest([decided, without])
            : decided;
    }

    private AccessDecision? WeighedOnce(IReadOnlyList<PlacedSentence> sentences, Case asked)
    {
        List<PlacedSentence> covering = [.. sentences];

        if (covering.Exists(placed => !placed.Sentence.IsDefault))
        {
            covering.RemoveAll(placed => placed.Sentence.IsDefault);
        }

        covering.RemoveAll(placed => covering.Exists(placed.IsSucceededBy));
        var ending = covering.Where(placed => !placed.IsLasting).ToList();
        covering.RemoveAll(placed => placed.IsLasting && ending.Exists(placed.IsSame));

        // An agent's yes set aside for this request can no longer set aside another Ask.
        if (covering.Exists(Replaces))
        {
            var replacing = covering.FindAll(Replaces);
            covering.RemoveAll(placed => placed.Answer == AccessRule.Allow && IsSetAside(placed, replacing));
            replacing.RemoveAll(placed => placed.Answer == AccessRule.Allow && !covering.Contains(placed));
            covering.RemoveAll(placed => placed.Answer == AccessRule.Ask && IsSetAside(placed, replacing));
        }

        static bool Replaces(PlacedSentence placed) => placed.Sentence is AccessSentence { SetsAside.Count: > 0 };

        List<PlacedSentence> own = [.. covering.Where(IsOwn)];

        if (own.Count > 0)
        {
            covering = [.. own, .. covering.Where(placed => placed is { Sentence.Who.Kind: AskerKind.AllAgents, Answer: not AccessRule.Allow } && !own.Exists(mine => IsWithin(mine, placed, asked)))];
        }

        return covering.Count == 0
            ? null
            : Strictest(covering.Where(placed => !covering.Exists(other => IsMoreExact(other, placed, asked) && !(own.Count > 0 && IsHeldNever(placed) && !IsOwn(other)))).Select(placed => new AccessDecision(placed.Answer, placed.Sentence.Id)));
    }

    // A shared answer may set aside an agent's own yes where it reaches, never a refusal or anything said since.
    private static bool IsSetAside(PlacedSentence placed, IEnumerable<PlacedSentence> covering) => placed.Answer != AccessRule.Block
        && covering.Any(other => other.Sentence is AccessSentence { SetsAside.Count: > 0 } wide
            && (placed.Answer == AccessRule.Ask || (placed.Sentence.Who.Kind == AskerKind.Agent && wide.Who == Who.AllAgents && wide.Answer != AccessRule.Allow))
            && wide.SetsAside.Contains(placed.Sentence.Id, StringComparer.Ordinal));

    // All agents' never holds against an agent with an answer of its own until that names its place, also where they themselves are asked inside it.
    private static bool IsHeldNever(PlacedSentence placed) => placed is { Sentence.Who.Kind: AskerKind.AllAgents, Answer: AccessRule.Block };

    private static bool IsOwn(PlacedSentence placed) => placed.Sentence.Who.Kind != AskerKind.AllAgents;

    /// <summary>Whether a sentence holds now and is about the asker, action and kind of value, wherever it applies.</summary>
    private static bool IsAbout(PlacedSentence placed, Case asked, AccessActions action) =>
        placed.Sentence.End?.HasPassed(asked.Now) != true
        && placed.Sentence.Who.Includes(asked.Request.Who)
        && (placed.Actions & action) == action
        && (placed.Kind is { } kind ? kind == asked.Kind : placed.Answer != AccessRule.Allow || !asked.Kind.NamedOnly);

    private bool Covers(PlacedSentence placed, Case asked, AccessActions action)
    {
        var place = placed.Place;
        var (item, field) = (asked.Item, asked.Request.Field);
        var isNever = placed.Answer == AccessRule.Block;

        return placed is { State: not (PlaceState.Missing or PlaceState.Ended), IsElsewhere: false }
            && IsAbout(placed, asked, action)
            && !(action == AccessActions.Read && !isNever && IsSpent(placed, asked.Request.Who))
            && !IsSpentInProject(placed, asked)
            && (!place.InSight || asked.IsShown)
            && (place.Item is null || string.Equals(place.Item, item.Id, StringComparison.Ordinal))
            && (place.Field is null || IsOn(place.Field, field) || (placed.Answer != AccessRule.Allow && item.Former.GetValueOrDefault(field, []).Any(former => IsOn(place.Field, former))))
            && (place.Fields is not { } group || IsIn(group, asked, placed.Answer == AccessRule.Allow))
            && (place.Folder is null || (item.Folders.Contains(place.Folder, StringComparer.Ordinal) && !(asked.IsPrivateKey && placed.Sentence is SightSentence { Sight: Sight.Shown })))
            && (place.Outside is not { } outside || IsOutside(outside, placed, asked))
            && (!IsWideYes(placed, asked) || Keeps(placed, asked))
            && (place.Pattern is null || (placed.Pattern is { } pattern && item.Name is { } name && IsReached(pattern.Reach(name, item.Tags), field, isNever)))
            && (place.Stages == StageKind.None ? asked.In is null && (placed.Answer != AccessRule.Allow || (asked.IsShown && asked.Judged.Doubted.Count == 0))
                : (place.Stages is null && place.Project is null && place.Names is null) || IsWhere(placed, asked.In) || IsByDoubt(placed, asked));

        bool IsOn(RequestSubject said, RequestSubject held) => isNever ? held.IsUnderBlockOf(said) : held == said;
    }

    // Only the agent's own scope holds these limits, so following all agents restores their answer.
    private bool IsSpentInProject(PlacedSentence placed, Case asked) =>
        asked.In is { } at && placed.Sentence is AccessSentence { Who.Kind: AskerKind.AllAgents, Answer: AccessRule.Allow } yes
        && _projectsOf[(asked.Request.Who, yes.Id)].Any(projects => at.Project is null || !projects.Contains(at.Project));

    // A yes of all agents' to read, given before the agent's own reading was last turned on.
    private bool IsSpent(PlacedSentence placed, Who who) => placed.Answer == AccessRule.Allow
        && Sentences.Reading.Any(reading => reading.Who == who && reading.SetsAside.Contains(placed.Sentence.Id, StringComparer.Ordinal));

    /// <summary>Whether what is asked for is of a kind outside projects: surely for a yes, and also where it may be for an ask or never.</summary>
    private static bool IsOutside(OutsideKind kind, PlacedSentence placed, Case asked) => kind == asked.Outside
        && (asked.In is null ? placed is not { Answer: AccessRule.Allow, Sentence: AccessSentence } || asked.Judged.Doubted.Count == 0
            : placed.Answer != AccessRule.Allow && asked.In.Membership != StageMembership.Member);

    private static bool IsWideYes(PlacedSentence placed, Case asked) =>
        placed is { Answer: AccessRule.Allow, Sentence: AccessSentence, Place.IsWide: true } && asked.Request.Who.Kind != AskerKind.Terminals;

    /// <summary>Whether a wide yes was given for what is asked for, which the asker still sees.</summary>
    private bool Keeps(PlacedSentence placed, Case asked) =>
        asked.IsShown && !asked.Item.IsKindUnknown && placed.Sentence is AccessSentence { Kept: { } kept }
        && (asked.In is not null || placed.Sentence.Who.Kind != AskerKind.AllAgents || !HasOwnScope(asked.Request.Who))
        && ((asked.In is null && (asked.Outside == OutsideKind.PrivateKeys ? kept.HasPrivateKeys : kept.Kinds.Contains(asked.Item.Kind)))
            || placed.Keeps.For(asked.Judged).Any(place => Covers(place, asked with { Kind = new RuledType(FieldType.Text) }, AccessActions.None)));

    /// <summary>Whether a sentence about a project, stage or kind of stage is about one the item is in; a yes only about one it is surely in, though what an agent sees goes by the tags where no project is named.</summary>
    private bool IsWhere(PlacedSentence placed, ItemPlace? at) =>
        at is not null
        && (placed.Place.Stages is not { } kind || IsOf(kind, at))
        && ((placed.Place.Project is null && placed.Place.Names is null) || placed.IsAt(at))
        && (placed.Answer != AccessRule.Allow || at.Membership == StageMembership.Member || (placed is { Sentence: SightSentence, Place.Project: null }));

    /// <summary>Whether an ask or never holds because the item left its place, or may be in it, and not because of where it is asked for.</summary>
    private bool IsByDoubt(PlacedSentence placed, Case asked) =>
        placed.Answer != AccessRule.Allow && !IsWhere(placed, asked.In) && asked.Judged.Doubted.Any(place => IsWhere(placed, place));

    /// <summary>Whether a field is in a group; in an item that may be in a project or not, in both of the groups it would be in, and in neither for a yes.</summary>
    private static bool IsIn(FieldGroup group, Case asked, bool isYes)
    {
        var field = asked.Request.Field;

        if (group == FieldGroup.Passwords)
        {
            return !field.IsAttachment && string.Equals(field.Name, "password", StringComparison.Ordinal);
        }

        var isDoubted = asked.Judged.Doubted.Count > 0;
        return field is { IsAttachment: false, IsCustom: true } && !(isYes && isDoubted) && group switch
        {
            FieldGroup.ProjectKeys => asked.In is not null || isDoubted,
            FieldGroup.CardFields => asked is { In: null, Item.Kind: ItemKind.Card },
            FieldGroup.IdentityFields => asked is { In: null, Item.Kind: ItemKind.Identity },
            _ => asked.In is null,
        };
    }

    /// <summary>Whether what a pattern reaches of an item covers a field; a never takes the whole item.</summary>
    private static bool IsReached(ExposureReach reach, RequestSubject field, bool isNever) =>
        reach == ExposureReach.Entry
        || (reach == ExposureReach.ProjectFields && (isNever || (!field.IsAttachment && EntryExposure.Permits(reach, field.Name))));

    private bool IsOf(StageKind kind, ItemPlace at) =>
        kind == StageKind.Any
        || (kind != StageKind.None && ((at.Stage is not null && _production.Contains(at.Stage)) || ((at.Stage is null || !_map.HasStage(at.Stage)) && EnvProfileNames.IsProtected(at.Named.Stage))) == (kind == StageKind.Production));

    /// <summary>
    /// Whether everything one sentence is about lies within the other, both covering the request: an item is inside the project, stage,
    /// folder and vault it is in now, a project inside its vault, and a field inside its kind. A folder can hold items in projects and
    /// outside them, so it is inside neither.
    /// </summary>
    private bool IsWithin(PlacedSentence inner, PlacedSentence outer, Case asked)
    {
        var (small, wide) = (inner.Place, outer.Place);
        // One that holds for an item no longer in its place, or that may not be, gives way only to a sentence about the item itself.
        if (inner.State == PlaceState.Unknown || IsByDoubt(inner, asked) || (small.Item is null && IsByDoubt(outer, asked))
            || (wide.Item is not null && small.Item is null)
            || (wide.Field is not null && small.Field != wide.Field)
            || (wide.Fields is not null && small.Fields != wide.Fields && small.Field is null)
            || (outer.Kind is not null && inner.Kind is null && (small.Field is null || wide.Field is not null)))
        {
            return false;
        }

        return small.Item is not null
            || ((wide.Outside is null || small.Outside == wide.Outside)
                && (wide.Project is null || (small.Project is not null && outer.IsAt(asked.In) && inner.IsAt(asked.In) && (wide.Stage is null || small.Stage is not null)))
                && (wide.Names is null || wide.Project is not null || small == wide)
                && (wide.Stages is not { } kind || IsOneOf(small, kind, asked.In))
                && (wide.Folder is null || (small.Folder is not null && Depth(small.Folder, asked) <= Depth(wide.Folder, asked)))
                && (wide.Pattern is null || string.Equals(wide.Pattern, small.Pattern, StringComparison.Ordinal)));
    }

    private bool IsOneOf(AccessPlace place, StageKind kind, ItemPlace? at) =>
        kind == StageKind.Any ? place.Project is not null || place.Stages is not null
        : kind == StageKind.None ? place.Stages == kind || place.Outside is not null
        : place.Stages == kind || (place.Stage is not null && at is not null && IsOf(kind, at));

    private static int Depth(string folder, Case asked) =>
        asked.Item.Folders.TakeWhile(held => !string.Equals(held, folder, StringComparison.Ordinal)).Count();

    /// <summary>Whether one sentence sets another aside, as <see cref="WeighedOnce"/> does.</summary>
    private bool Outweighs(PlacedSentence one, PlacedSentence other, Case asked) =>
        other.Sentence.Who.Kind == AskerKind.AllAgents && one.Sentence.Who.Kind != AskerKind.AllAgents
            ? other.Answer != AccessRule.Block || IsWithin(one, other, asked)
            : IsMoreExact(one, other, asked);

    private bool IsMoreExact(PlacedSentence one, PlacedSentence other, Case asked) =>
        IsNarrower(one, other, asked) && !IsNarrower(other, one, asked);

    private bool IsNarrower(PlacedSentence one, PlacedSentence other, Case asked) =>
        (other.Sentence.Who.Kind == AskerKind.AllAgents || one.Sentence.Who.Kind != AskerKind.AllAgents)
        && IsWithin(one, other, asked);
}
