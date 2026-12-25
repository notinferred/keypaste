using Keypaste.Core.Projects;

namespace Keypaste.Core.Agents;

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

    /// <summary>What every ID of its project and stage leads to, the first its own and the rest, for an ask or never, what they became.</summary>
    internal IReadOnlyList<(string Project, string? Stage)> Reaches { get; init; } = [];

    /// <summary>Whether it is another vault's.</summary>
    internal bool IsElsewhere { get; init; }

    /// <summary>Whether two sentences are for the same asker, place and kind, both the person's or both defaults.</summary>
    internal bool IsSame(PlacedSentence other) =>
        Sentence.IsDefault == other.Sentence.IsDefault && Sentence.Who == other.Sentence.Who && Kind == other.Kind && Meant == other.Meant;

    /// <summary>
    /// Whether another, for the same asker and kind, is about the very project or stage this one's became once restored. That one had no ID
    /// before, so the other was said later and decides there.
    /// </summary>
    internal bool IsSucceededBy(PlacedSentence later) =>
        Sentence.IsDefault == later.Sentence.IsDefault && Sentence.Who == later.Sentence.Who && Kind == later.Kind
        && later.Reaches is [var now, ..] && (now.Stage is null) == (Place.Stage is null) && Reaches.Skip(1).Contains(now)
        && Place with { Project = null, Stage = null, Names = null } == later.Place with { Project = null, Stage = null, Names = null };

    /// <summary>The place by its IDs, whatever its names were when each sentence was written.</summary>
    private AccessPlace Meant => Reaches is [var own, ..] ? Place with { Project = own.Project, Stage = own.Stage, Names = null } : Place;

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

/// <summary>
/// What sentences answer in one open vault. Reading them finds what each means there, so nothing is decided by sentences that weren't
/// followed. Every request gets one answer, and the order the sentences are in never changes it.
/// </summary>
/// <remarks>
/// <para>
/// It is read again after each change to the vault, one synced from another computer included, and <see cref="Sentences"/> is saved each
/// time <see cref="HasChanged"/> is set. Reading keeps only a vault met for the first time, the ID and today's name of a project a
/// sentence names, and that a yes has ended, so a missed save makes no answer looser. Nothing read while <see cref="MayBe"/> is open is kept.
/// </para>
/// <para>A key is judged by the stage it is asked for in, and by every stage it is in when none is named, the strictest answer deciding.
/// A yes needs the item to be a <see cref="Projects.StageMembership.Member"/> there. An ask or never also holds for each stage the item may
/// be in, and for each it left unless it is asked for in another it is a member of, as before it left.</para>
/// <para>What the person wrote beats a default. An agent's own sentence beats one for all agents, except a never for all agents that the
/// agent's sentence names neither the place of nor one inside it. A more exact sentence beats a wider one, one with an end sets aside the
/// lasting one it was written over, and of those left the strictest decides.</para>
/// <para>A yes covers a setup key, private key or passkey only by naming that kind, so one about a one-time code never releases its setup
/// key. An ask and a never cover them unnamed.</para>
/// <para>Where an item's tags and links disagree, only a yes for the item itself goes unasked.</para>
/// </remarks>
public sealed class LinkedAccess
{
    private readonly AccessMap _map;
    private readonly VaultInUse _vault;
    private readonly IReadOnlyList<PlacedSentence> _access;
    private readonly IReadOnlyList<PlacedSentence> _seen;
    private readonly ILookup<string, FieldKind> _keptKinds;
    private readonly HashSet<string> _production;

    internal LinkedAccess(AccessMap map, AccessSentences sentences, bool hasChanged, IReadOnlyList<PlacedSentence> access, IReadOnlyList<PlacedSentence> seen, VaultInUse vault)
    {
        _map = map;
        Sentences = sentences;
        HasChanged = hasChanged;
        _access = access;
        _seen = seen;
        _vault = vault;
        _production = [.. sentences.ProductionStages.SelectMany(map.StagesOf)];
        _keptKinds = sentences.KeptKinds.ToLookup(kept => kept.Item, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Reads what sentences mean in the open vault, which writes nothing.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="identity">The vault as every keypaste process names it, by its path.</param>
    /// <param name="sentences">The sentences.</param>
    /// <returns>What decides requests until the vault or the sentences change.</returns>
    /// <exception cref="ArgumentException">A sentence's place has parts that don't go together.</exception>
    public static LinkedAccess Read(Vault vault, Home.VaultIdentity identity, AccessSentences sentences)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(sentences);
        return AccessMap.Read(vault, identity.Key).Follow(sentences);
    }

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
        [.. _access.Concat(_seen).Where(placed => placed.State != PlaceState.Found).Select(placed => new AccessAttention(placed.Sentence.Id, placed.State))];

    /// <summary>
    /// The sentences with one more, in place of the one before for the same asker, action, place and kind, a default for a default. One
    /// with an end replaces only another with an end: a lasting one is set aside while it holds and decides again after.
    /// </summary>
    /// <param name="sentence">The sentence. <see cref="Projects.ProjectRecords.EnsurePlace"/> gives a project or stage without an ID the one to write it with.</param>
    /// <returns>The sentences to save and read again.</returns>
    /// <exception cref="InvalidOperationException"><see cref="MayBe"/> is open.</exception>
    public AccessSentences With(AccessSentence sentence)
    {
        ArgumentNullException.ThrowIfNull(sentence);

        var added = Added(sentence);
        List<AccessSentence> kept = [];

        foreach (var held in _access)
        {
            var rest = IsReplaced(held, added) ? held.Actions & ~sentence.Actions : held.Actions;

            if (rest != AccessActions.None)
            {
                kept.Add(rest == held.Actions ? (AccessSentence)held.Sentence : (AccessSentence)held.Sentence with { Actions = rest });
            }
        }

        return Sentences with { Access = [.. kept, .. added.Select(placed => (AccessSentence)placed.Sentence)] };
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
        : throw new InvalidOperationException("the person hasn't said which vault this is");

    private static bool IsReplaced(PlacedSentence held, IReadOnlyList<PlacedSentence> added) =>
        added.Any(placed => held.IsSame(placed) && (placed.Sentence.End is null || held.Sentence.End is not null));

    /// <summary>
    /// The sentences that stop refusing or asking, or start allowing, where a stage's new name says another kind than its old one, so the
    /// person is asked before it is renamed. Adding a production stage to <see cref="AccessSentences.ProductionStages"/> first keeps it one.
    /// </summary>
    /// <param name="stage">Any ID the stage has.</param>
    /// <param name="name">The name it is to have.</param>
    /// <returns>Their IDs; none for a stage that stays what it is.</returns>
    public IReadOnlyList<string> LoosenedByRename(string stage, string name)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(name);

        var key = _map.StagesOf(stage)[0];
        var wasProduction = _map.NamesOf(key).Any(EnvProfileNames.IsProtected);

        if (_production.Contains(key) || wasProduction == EnvProfileNames.IsProtected(name))
        {
            return [];
        }

        var (before, after) = wasProduction ? (StageKind.Production, StageKind.Development) : (StageKind.Development, StageKind.Production);
        return [.. _access.Concat(_seen).Where(placed => !placed.IsElsewhere && placed.Place.Stages == (placed.Answer == AccessRule.Allow ? after : before)).Select(placed => placed.Sentence.Id)];
    }

    /// <summary>A request for one field of a live item.</summary>
    /// <param name="who">Who asks: an agent, or terminals.</param>
    /// <param name="action">The one thing asked for.</param>
    /// <param name="item">The item's UUID as hex.</param>
    /// <param name="field">The field.</param>
    /// <param name="kind">The kind of value it holds.</param>
    /// <param name="askedIn">The stage it is asked for in, or null when none was named.</param>
    /// <returns>The request, or null when no live item has the UUID.</returns>
    /// <exception cref="ArgumentException">It isn't about one action.</exception>
    public AccessRequest? Request(Who who, AccessActions action, string item, RequestSubject field, RuledType kind, KeyStage? askedIn = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _map.Find(item) is { Count: > 0 } found ? new AccessRequest(this, who, action, Judged(found, askedIn), field, kind) : null;
    }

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

    /// <summary>When an agent may suggest a setting: by its own sentence, then all agents', then once the person brought it up.</summary>
    /// <param name="who">The agent.</param>
    /// <returns>When, and the deciding sentence's ID.</returns>
    public (SuggestWhen When, string? By) Suggests(Who who)
    {
        var decided = Sentences.Suggestions
            .Where(sentence => sentence.Who.Includes(who))
            .OrderBy(sentence => sentence.Who != who)
            .ThenBy(sentence => sentence.When switch { SuggestWhen.Never => 0, SuggestWhen.BroughtUp => 1, _ => 2 })
            .ThenBy(sentence => sentence.Id, StringComparer.Ordinal)
            .FirstOrDefault();

        return (decided?.When ?? SuggestWhen.BroughtUp, decided?.Id);
    }

    /// <summary>Each item in the stage asked for, or in every stage it is in when none was named or it isn't in that one.</summary>
    private IReadOnlyList<JudgedItem> Judged(IReadOnlyList<MappedItem> items, KeyStage? askedIn)
    {
        return [.. items.SelectMany(Of)];

        IEnumerable<JudgedItem> Of(MappedItem item)
        {
            var places = _map.PlacesOf(item);

            // A tag that surely means one of two projects sharing its name leaves the other only as a place the item may be in.
            List<ItemPlace> held = [.. places.Where(place => place.Membership is StageMembership.Member or StageMembership.Asks)
                .GroupBy(place => place.Named).SelectMany(same => same.Any(place => place.Membership == StageMembership.Member) ? same.Where(place => place.Membership == StageMembership.Member) : same)];
            List<ItemPlace> asked = [.. held.Where(place => place.Named == askedIn)];
            var judged = asked.Count > 0 ? asked : held;
            var isCertain = asked.Count > 0 && asked.TrueForAll(place => place.Membership == StageMembership.Member);
            List<ItemPlace> doubted = [.. places.Where(place => place.Membership == StageMembership.Asks || (place.Membership == StageMembership.Left && !isCertain))];
            return judged.Count > 0 ? judged.Select(place => new JudgedItem(item, place, doubted)) : [new JudgedItem(item, null, doubted)];
        }
    }

    internal AccessDecision Decide(AccessRequest request, DateTimeOffset now) => Strictest(
        (from judged in request.JudgedIn
         from kind in KindsOf(request, judged.Item)
         select DecideIn(new Case(request, kind, judged, now)))
        .Concat(from judged in request.JudgedIn
                from kind in LostKindsOf(request, judged.Item)
                let decided = DecideIn(new Case(request, kind, judged, now))
                where decided.Answer != AccessRule.Allow
                select decided with { Answer = AccessRule.Ask }));

    internal (Sight Sight, string? By) Sees(AccessRequest request, DateTimeOffset now)
    {
        var most = request.JudgedIn.Select(judged => SeenIn(new Case(request, request.Kind, judged, now))).OrderBy(seen => DecidedRule.Strictness(seen.Answer)).ThenBy(seen => seen.By, StringComparer.Ordinal).First();
        return (most.Answer switch { AccessRule.Allow => Sight.Shown, AccessRule.Block => Sight.Never, _ => Sight.Unlisted }, most.By);
    }

    internal static AccessDecision Strictest(IEnumerable<AccessDecision> decisions) =>
        decisions.OrderByDescending(decision => DecidedRule.Strictness(decision.Answer)).ThenBy(decision => decision.By, StringComparer.Ordinal).FirstOrDefault()
        ?? new AccessDecision(AccessRule.Block, null);

    /// <summary>A request in one of the stages and as one of the kinds it is judged by.</summary>
    /// <param name="Request">The request.</param>
    /// <param name="Kind">The kind.</param>
    /// <param name="Judged">The item and where.</param>
    /// <param name="Now">The time.</param>
    /// <param name="IsShown">Whether the asker sees it there.</param>
    private sealed record Case(AccessRequest Request, RuledType Kind, JudgedItem Judged, DateTimeOffset Now, bool IsShown = false)
    {
        internal MappedItem Item => Judged.Item;

        internal ItemPlace? In => Judged.In;
    }

    private IEnumerable<RuledType> KindsOf(AccessRequest request, MappedItem item) =>
        _keptKinds[item.Id].Where(kept => kept.Field == request.Field).Select(kept => kept.Kind).Prepend(request.Kind).Distinct();

    /// <summary>The kinds kept for a field the item no longer has, which one it isn't known to have had may be, renamed.</summary>
    private IEnumerable<RuledType> LostKindsOf(AccessRequest request, MappedItem item) =>
        request.Field.IsCustom && !_keptKinds[item.Id].Any(kept => kept.Field == request.Field)
            ? _keptKinds[item.Id].Where(kept => kept.Field.IsCustom && !item.Subjects.Contains(kept.Field)).Select(kept => kept.Kind).Distinct()
            : [];

    private AccessDecision SeenIn(Case asked)
    {
        // None names a kind, and any kind that must be named would hide what is shown.
        asked = asked with { Kind = new RuledType(FieldType.Text) };
        return UnlessLost(_seen, Weighed(_seen, asked, AccessActions.None) ?? new AccessDecision(AccessRule.Ask, null), asked, AccessActions.None, YesesOn(_seen, asked, AccessActions.None));
    }

    private AccessDecision DecideIn(Case asked)
    {
        var seen = SeenIn(asked);

        if (seen.Answer == AccessRule.Block)
        {
            return seen;
        }

        // A never about what is seen refuses every action, so one that can't be found leaves no yes either.
        asked = asked with { IsShown = seen.Answer == AccessRule.Allow };
        return UnlessLost(_seen, Answered(asked, asked.Request.Action), asked, AccessActions.None, YesesOn(_access, asked, asked.Request.Action), neversOnly: true);
    }

    private AccessDecision Answered(Case asked, AccessActions action)
    {
        var decided = action == AccessActions.Make && FollowsUse(asked) is { } followed
            ? followed
            : Weighed(_access, asked, action) ?? new AccessDecision(AccessRule.Block, null);

        return UnlessLost(_access, decided, asked, action, YesesOn(_access, asked, action));
    }

    /// <summary>
    /// The answer for using the stage's keys, which making one there takes unless a sentence about making says otherwise. What all agents
    /// may make gives nothing to an agent whose own sentences are about using, and still holds it back.
    /// </summary>
    private AccessDecision? FollowsUse(Case asked)
    {
        var making = Weighed(_access, asked, AccessActions.Make);
        var isOwnMake = _access.Any(placed => IsOwn(placed) && Covers(placed, asked, AccessActions.Make));
        var isOwnUse = _access.Any(placed => IsOwn(placed) && (Covers(placed, asked, AccessActions.Commands) || Covers(placed, asked, AccessActions.WebRequests)));

        if (making is not null && (isOwnMake || !isOwnUse))
        {
            return null;
        }

        IEnumerable<AccessDecision> used = [Answered(asked, AccessActions.Commands), Answered(asked, AccessActions.WebRequests)];
        return Strictest(making is { Answer: not AccessRule.Allow } ? used.Append(making) : used);

        static bool IsOwn(PlacedSentence placed) => placed.Sentence is { Who.Kind: AskerKind.Agent, IsDefault: false };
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
        var unsure = sentences.Where(placed => (placed.State == PlaceState.Unknown || (!isNamed && MayBeRenamed(placed, asked))) && (neversOnly ? placed.Answer == AccessRule.Block : placed.Answer != AccessRule.Allow) && IsAbout(placed, asked, action))
            .MinBy(placed => placed.Sentence.Id, StringComparer.Ordinal);
        var isDoubted = action != AccessActions.None
            && (MayBe.Count > 0 || (asked.In is { Membership: not StageMembership.Member } && onItem.Count == 0));
        return unsure is not null || isDoubted ? new AccessDecision(AccessRule.Ask, unsure?.Sentence.Id) : decided;
    }

    /// <summary>The yeses that cover a request by naming its item, or its field.</summary>
    private List<PlacedSentence> YesesOn(IReadOnlyList<PlacedSentence> sentences, Case asked, AccessActions action) =>
        [.. sentences.Where(placed => placed.Answer == AccessRule.Allow && placed.Place.Item is not null && Covers(placed, asked, action))];

    /// <summary>Whether a sentence is a never on another field of the item, which held none of the name asked for when it was said.</summary>
    private static bool MayBeRenamed(PlacedSentence placed, Case asked) =>
        placed is { IsElsewhere: false, Answer: AccessRule.Block, Place: { Field: { } field, Item: { } item } }
        && string.Equals(item, asked.Item.Id, StringComparison.Ordinal)
        && asked.Request.Field != field && asked.Request.Field.IsCustom && !placed.Sentence.OtherFields.Contains(asked.Request.Field);

    /// <summary>What the sentences covering a request come to, or null when none does.</summary>
    private AccessDecision? Weighed(IReadOnlyList<PlacedSentence> sentences, Case asked, AccessActions action)
    {
        List<PlacedSentence> covering = [.. sentences.Where(placed => Covers(placed, asked, action))];

        if (covering.Exists(placed => !placed.Sentence.IsDefault))
        {
            covering.RemoveAll(placed => placed.Sentence.IsDefault);
        }

        covering.RemoveAll(placed => covering.Exists(placed.IsSucceededBy));
        var ending = covering.Where(placed => placed.Sentence.End is not null).ToList();
        covering.RemoveAll(placed => placed.Sentence.End is null && ending.Exists(placed.IsSame));

        List<PlacedSentence> own = [.. covering.Where(placed => placed.Sentence.Who.Kind != AskerKind.AllAgents)];

        if (own.Count > 0)
        {
            covering = [.. own, .. covering.Where(placed => placed is { Sentence.Who.Kind: AskerKind.AllAgents, Answer: AccessRule.Block } && !own.Exists(mine => IsWithin(mine, placed, asked)))];
        }

        return covering.Count == 0
            ? null
            : Strictest(covering.Where(placed => !covering.Exists(other => IsMoreExact(other, placed, asked))).Select(placed => new AccessDecision(placed.Answer, placed.Sentence.Id)));
    }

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
            && (!place.InSight || asked.IsShown)
            && (place.Item is null || string.Equals(place.Item, item.Id, StringComparison.Ordinal))
            && (place.Field is null || (isNever ? field.IsUnderBlockOf(place.Field) : field == place.Field))
            && (place.Folder is null || item.Folders.Contains(place.Folder, StringComparer.Ordinal))
            && (place.Pattern is null || (placed.Pattern is { } pattern && item.Name is { } name && IsReached(pattern.Reach(name, item.Tags), field, isNever)))
            && ((place.Stages is null && place.Project is null && place.Names is null) || IsWhere(placed, asked.In) || IsByDoubt(placed, asked));
    }

    /// <summary>Whether a sentence about a project, stage or kind of stage is about one the item is in; a yes only about one it is surely in, though what an agent sees goes by the tags where no project is named.</summary>
    private bool IsWhere(PlacedSentence placed, ItemPlace? at) =>
        at is not null
        && (placed.Place.Stages is not { } kind || IsOf(kind, at))
        && ((placed.Place.Project is null && placed.Place.Names is null) || placed.IsAt(at))
        && (placed.Answer != AccessRule.Allow || at.Membership == StageMembership.Member || (placed is { Sentence: SightSentence, Place.Project: null }));

    /// <summary>Whether an ask or never holds because the item left its place, or may be in it, and not because of where it is asked for.</summary>
    private bool IsByDoubt(PlacedSentence placed, Case asked) =>
        placed.Answer != AccessRule.Allow && !IsWhere(placed, asked.In) && asked.Judged.Doubted.Any(place => IsWhere(placed, place));

    /// <summary>Whether what a pattern reaches of an item covers a field; a never takes the whole item.</summary>
    private static bool IsReached(ExposureReach reach, RequestSubject field, bool isNever) =>
        reach == ExposureReach.Entry
        || (reach == ExposureReach.ProjectFields && (isNever || (!field.IsAttachment && EntryExposure.Permits(reach, field.Name))));

    private bool IsOf(StageKind kind, ItemPlace at) =>
        kind == StageKind.Any
        || (EnvProfileNames.IsProtected(at.Named.Stage) || (at.Stage is not null && _production.Contains(at.Stage))) == (kind == StageKind.Production);

    /// <summary>
    /// Whether everything one sentence is about lies within the other, both covering the request: an item is inside the project, stage,
    /// folder and vault it is in now, a project inside its vault, and a field inside its kind.
    /// </summary>
    private bool IsWithin(PlacedSentence inner, PlacedSentence outer, Case asked)
    {
        var (small, wide) = (inner.Place, outer.Place);
        // One that holds for an item no longer in its place, or that may not be, gives way only to a sentence about the item itself.
        if (inner.State == PlaceState.Unknown || IsByDoubt(inner, asked) || (small.Item is null && IsByDoubt(outer, asked))
            || (wide.Item is not null && small.Item is null)
            || (wide.Field is not null && small.Field != wide.Field)
            || (outer.Kind is not null && inner.Kind is null && (small.Field is null || wide.Field is not null)))
        {
            return false;
        }

        return small.Item is not null
            || ((wide.Vault is null || small.Vault is not null)
                && (!wide.InSight || small.InSight || small.IsPartOfAVault || (wide.Vault is null && small.Vault is not null))
                && (wide.Project is null || (small.Project is not null && outer.IsAt(asked.In) && inner.IsAt(asked.In) && (wide.Stage is null || small.Stage is not null)))
                && (wide.Names is null || wide.Project is not null || small == wide)
                && (wide.Stages is not { } kind || IsOneOf(small, kind, asked.In))
                && (wide.Folder is null || (small.Folder is not null && Depth(small.Folder, asked) <= Depth(wide.Folder, asked)))
                && (wide.Pattern is null || string.Equals(wide.Pattern, small.Pattern, StringComparison.Ordinal)));
    }

    private bool IsOneOf(AccessPlace place, StageKind kind, ItemPlace? at) =>
        kind == StageKind.Any ? place.Project is not null || place.Stages is not null
        : place.Stages == kind || (place.Stage is not null && at is not null && IsOf(kind, at));

    private static int Depth(string folder, Case asked) =>
        asked.Item.Folders.TakeWhile(held => !string.Equals(held, folder, StringComparison.Ordinal)).Count();

    private bool IsMoreExact(PlacedSentence one, PlacedSentence other, Case asked) =>
        IsNarrower(one, other, asked) && !IsNarrower(other, one, asked);

    private bool IsNarrower(PlacedSentence one, PlacedSentence other, Case asked) =>
        (other.Sentence.Who.Kind == AskerKind.AllAgents || one.Sentence.Who.Kind != AskerKind.AllAgents)
        && (one.Actions & ~other.Actions) == 0
        && IsWithin(one, other, asked);
}
