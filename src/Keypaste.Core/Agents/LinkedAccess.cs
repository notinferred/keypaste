namespace Keypaste.Core.Agents;

/// <summary>What became of a sentence's place in the open vault.</summary>
public enum PlaceState
{
    /// <summary>It is there, or nothing says it ever was.</summary>
    Found = 0,

    /// <summary>An ask or never whose project or folder is gone, or which has items under a former name: it still covers them.</summary>
    Held = 1,

    /// <summary>An ask or never of which nothing was found: until the person looks at it, no request it could be about goes unasked.</summary>
    Unknown = 2,

    /// <summary>The place isn't in the vault, or a yes names a project and no vault it is in, so the sentence covers nothing.</summary>
    Missing = 3,

    /// <summary>The project a yes was given for is gone, or had no record to know it by, and another under the same name doesn't bring it back.</summary>
    Ended = 4,
}

/// <summary>A sentence the person should look at.</summary>
/// <param name="Id">The sentence's ID.</param>
/// <param name="State">What became of its place.</param>
public sealed record AccessAttention(string Id, PlaceState State);

/// <summary>A sentence and where its place is now, by the names used now.</summary>
internal sealed record PlacedSentence(AccessStatement Sentence, AccessPlace Place, PlaceState State)
{
    /// <summary>The place's pattern, read.</summary>
    internal EntryExposure? Pattern { get; init; }

    /// <summary>What an ask or never covers outside its place, each item in the stage it is there in; an empty item is one to be made.</summary>
    internal IReadOnlySet<(string Item, KeyStage? Stage)> Held { get; init; } = new HashSet<(string, KeyStage?)>();

    /// <summary>Whether an ask or never's project is gone, so that any other sentence about one of its name is about that one.</summary>
    internal bool IsLost { get; init; }

    /// <summary>Whether a later sentence took its place in this vault.</summary>
    internal bool IsReplaced { get; init; }

    /// <summary>Whether two sentences are for the same asker and place, both the person's or both defaults.</summary>
    internal bool IsSame(PlacedSentence other) => IsAlike(other) && Place == other.Place && !IsLost && !other.IsLost;

    internal bool IsAlike(PlacedSentence other) => Sentence.IsDefault == other.Sentence.IsDefault && Sentence.Who == other.Sentence.Who && Kind == other.Kind;

    internal AccessActions Actions => Sentence is AccessSentence access ? access.Actions : AccessActions.None;

    internal RuledType? Kind => (Sentence as AccessSentence)?.Kind;

    /// <summary>The sentence's answer; what is seen is weighed alike, from shown to never, though nobody is asked about it.</summary>
    internal AccessRule Answer => Sentence switch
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
/// time <see cref="HasChanged"/> is set. A yes holds its project's ID from when it was added, so a missed save never widens one. An ask or
/// never that wasn't saved loses what the vault doesn't keep itself: an item that was in its folder, or in its project if that has no
/// record or was deleted by another app, isn't covered once the folder or project is gone, and a project without a record is lost when it
/// is renamed. The records keep what a deletion in keypaste took, and the names a project had.
/// </para>
/// <para>A key is judged by the stage it is asked for in, and by every stage it is in when none is named, the strictest answer deciding.</para>
/// <para>What the person wrote beats a default. An agent's own sentence beats one for all agents, except a never for all agents that the
/// agent's sentence names neither the place of nor one inside it. A more exact sentence beats a wider one, one with an end sets aside the
/// lasting one it was written over, and of those left the strictest decides.</para>
/// <para>A yes covers a setup key, private key or passkey only by naming that kind, so one about a one-time code never releases its setup
/// key. An ask and a never cover them unnamed.</para>
/// </remarks>
public sealed class LinkedAccess
{
    private readonly AccessMap _map;
    private readonly IReadOnlyList<PlacedSentence> _access;
    private readonly IReadOnlyList<PlacedSentence> _seen;
    private readonly ILookup<string, FieldKind> _keptKinds;

    internal LinkedAccess(AccessMap map, AccessSentences sentences, bool hasChanged, IReadOnlyList<PlacedSentence> access, IReadOnlyList<PlacedSentence> seen)
    {
        _map = map;
        Sentences = sentences;
        HasChanged = hasChanged;
        _access = access;
        _seen = seen;
        _keptKinds = sentences.KeptKinds.ToLookup(kept => kept.Item, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Reads what sentences mean in the open vault, which writes nothing.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="sentences">The sentences.</param>
    /// <returns>What decides requests until the vault or the sentences change.</returns>
    /// <exception cref="ArgumentException">A sentence's place has parts that don't go together.</exception>
    public static LinkedAccess Read(Vault vault, AccessSentences sentences)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(sentences);
        return AccessMap.Read(vault).Follow(sentences);
    }

    /// <summary>The vault's own ID, which stays when its file is moved, renamed or restored from a backup.</summary>
    public string Vault => _map.Vault;

    /// <summary>The sentences to keep, with what reading them found.</summary>
    public AccessSentences Sentences { get; }

    /// <summary>Whether <see cref="Sentences"/> differ from those read, and so are to be saved.</summary>
    public bool HasChanged { get; }

    /// <summary>The sentences the person should look at.</summary>
    public IReadOnlyList<AccessAttention> Attention =>
        [.. _access.Concat(_seen).Where(placed => placed.State != PlaceState.Found).Select(placed => new AccessAttention(placed.Sentence.Id, placed.State))];

    /// <summary>Where a sentence is about in this vault, its project and stage named as they are now.</summary>
    /// <param name="id">The sentence's ID.</param>
    /// <returns>The place, or null when no sentence has the ID.</returns>
    public AccessPlace? PlaceOf(string id) => _access.Concat(_seen).FirstOrDefault(placed => string.Equals(placed.Sentence.Id, id, StringComparison.Ordinal))?.Place;

    /// <summary>
    /// The sentences with one more, in place of the one before for the same asker, action, place and kind, a default for a default. One
    /// with an end replaces only another with an end: a lasting one is set aside while it holds and decides again after. One about a
    /// project that is gone stays, since the new one is about another.
    /// </summary>
    /// <param name="sentence">The sentence. A yes about a project covers nothing unless <see cref="Projects.ProjectRecords.EnsurePlace"/> gave the project an ID before this was read.</param>
    /// <returns>The sentences to save and read again.</returns>
    public AccessSentences With(AccessSentence sentence)
    {
        ArgumentNullException.ThrowIfNull(sentence);

        var added = _map.Place(sentence);
        List<AccessSentence> kept = [];

        foreach (var placed in _access)
        {
            var held = (AccessSentence)placed.Sentence;
            var left = (AccessSentence?)LeftOf(placed, added);

            if (ReferenceEquals(left, held))
            {
                kept.Add(held);
                continue;
            }

            var rest = held.Actions & ~sentence.Actions;
            var other = held.Actions & sentence.Actions;

            if (rest != AccessActions.None)
            {
                kept.Add(held with { Actions = rest });
            }

            if (left is not null && other != AccessActions.None)
            {
                kept.Add(left with { Id = rest == AccessActions.None ? held.Id : AccessStatement.NewId(), Actions = other });
            }
        }

        return Sentences with { Access = [.. kept, (AccessSentence)added.Sentence] };
    }

    /// <summary>The sentences with one more about what is seen, in place of the one before for the same asker and place, as <see cref="With(AccessSentence)"/> does.</summary>
    /// <param name="sentence">The sentence.</param>
    /// <returns>The sentences to save and read again.</returns>
    public AccessSentences With(SightSentence sentence)
    {
        ArgumentNullException.ThrowIfNull(sentence);

        var added = _map.Place(sentence);
        return Sentences with { Seen = [.. _seen.Select(placed => (SightSentence?)LeftOf(placed, added)).OfType<SightSentence>(), (SightSentence)added.Sentence] };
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
        return _map.Find(item) is { Count: > 0 } found ? new AccessRequest(this, who, action, found, field, kind, askedIn) : null;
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
        return new AccessRequest(this, who, action, [new MappedItem(string.Empty, null, tags, [.. folders.Select(folder => folder.ToLowerInvariant())])], field, kind, null);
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

    internal AccessDecision Decide(AccessRequest request, DateTimeOffset now) => Strictest(
        from judged in request.JudgedIn
        from kind in KindsOf(request, judged.Item)
        select DecideIn(new Case(request, kind, judged.Item, judged.Stage, now)));

    internal (Sight Sight, string? By) Sees(AccessRequest request, DateTimeOffset now)
    {
        var most = request.JudgedIn.Select(judged => SeenIn(new Case(request, request.Kind, judged.Item, judged.Stage, now))).OrderBy(seen => DecidedRule.Strictness(seen.Answer)).ThenBy(seen => seen.By, StringComparer.Ordinal).First();
        return (most.Answer switch { AccessRule.Allow => Sight.Shown, AccessRule.Block => Sight.Never, _ => Sight.Unlisted }, most.By);
    }

    internal static AccessDecision Strictest(IEnumerable<AccessDecision> decisions) =>
        decisions.OrderByDescending(decision => DecidedRule.Strictness(decision.Answer)).ThenBy(decision => decision.By, StringComparer.Ordinal).FirstOrDefault()
        ?? new AccessDecision(AccessRule.Block, null);

    /// <summary>A request in one of the stages and as one of the kinds it is judged by.</summary>
    /// <param name="Request">The request.</param>
    /// <param name="Kind">The kind.</param>
    /// <param name="Item">The item.</param>
    /// <param name="Stage">The stage, or null for a key in no project.</param>
    /// <param name="Now">The time.</param>
    /// <param name="IsShown">Whether the asker sees it there.</param>
    private sealed record Case(AccessRequest Request, RuledType Kind, MappedItem Item, KeyStage? Stage, DateTimeOffset Now, bool IsShown = false);

    /// <summary>
    /// What of a sentence the one added leaves: all where they aren't for the same thing, nothing where they are. Of one about every vault
    /// that is this project's under another name, or was replaced under the name alone, the rest of its projects.
    /// </summary>
    private static AccessStatement? LeftOf(PlacedSentence placed, PlacedSentence added)
    {
        var (held, now) = (placed.Sentence, added.Place);

        if (!placed.IsAlike(added) || (added.Sentence.End is not null && held.End is null))
        {
            return held;
        }

        if (now.Vault is not null || now.Project is null)
        {
            return placed.IsSame(added) ? null : held;
        }

        // A yes about no vault covers nothing, so it takes nothing's place.
        var isAbout = placed.Place with { Project = now.Project, Stage = now.Stage } == now && placed.Place is { Project: not null, Vault: null };

        if (!isAbout || added.Answer == AccessRule.Allow)
        {
            return held;
        }

        var isNameReplaced = held.IsNameReplaced || (held.Place.Project, held.Place.Stage) == (now.Project, now.Stage);
        List<PlaceLink> links =
        [
            .. held.Links.Select(link => !link.IsLost && (link.Project, link.Stage) == (now.Project, now.Stage) ? link with { IsReplaced = true } : link)
                .Where(link => !isNameReplaced || !link.IsReplaced),
        ];

        return !isNameReplaced ? links.SequenceEqual(held.Links) ? held : held with { Links = links }
            : links.Count > 0 ? held with { Links = links, IsNameReplaced = true }
            : null;
    }

    private IEnumerable<RuledType> KindsOf(AccessRequest request, MappedItem item) =>
        _keptKinds[item.Id].Where(kept => kept.Field == request.Field).Select(kept => kept.Kind).Prepend(request.Kind).Distinct();

    private AccessDecision SeenIn(Case asked)
    {
        // None names a kind, and any kind that must be named would hide what is shown.
        asked = asked with { Kind = new RuledType(FieldType.Text) };
        return UnlessLost(_seen, Weighed(_seen, asked, AccessActions.None) ?? new AccessDecision(AccessRule.Ask, null), asked, AccessActions.None);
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
        return UnlessLost(_seen, Answered(asked, asked.Request.Action), asked, AccessActions.None, neversOnly: true);
    }

    private AccessDecision Answered(Case asked, AccessActions action)
    {
        var decided = action == AccessActions.Make && FollowsUse(asked) is { } followed
            ? followed
            : Weighed(_access, asked, action) ?? new AccessDecision(AccessRule.Block, null);

        return UnlessLost(_access, decided, asked, action);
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

    /// <summary>A yes, or an ask in its place while a sentence that could forbid it can't be found (<see cref="PlaceState.Unknown"/>).</summary>
    private static AccessDecision UnlessLost(IReadOnlyList<PlacedSentence> sentences, AccessDecision decided, Case asked, AccessActions action, bool neversOnly = false) =>
        decided.Answer == AccessRule.Allow
        && sentences.Where(placed => placed.State == PlaceState.Unknown && (neversOnly ? placed.Answer == AccessRule.Block : placed.Answer != AccessRule.Allow) && IsAbout(placed, asked, action))
            .MinBy(placed => placed.Sentence.Id, StringComparer.Ordinal) is { } unknown
            ? new AccessDecision(AccessRule.Ask, unknown.Sentence.Id)
            : decided;

    /// <summary>What the sentences covering a request come to, or null when none does.</summary>
    private AccessDecision? Weighed(IReadOnlyList<PlacedSentence> sentences, Case asked, AccessActions action)
    {
        List<PlacedSentence> covering = [.. sentences.Where(placed => Covers(placed, asked, action))];

        if (covering.Exists(placed => !placed.Sentence.IsDefault))
        {
            covering.RemoveAll(placed => placed.Sentence.IsDefault);
        }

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

        return placed is { State: not (PlaceState.Missing or PlaceState.Ended), IsReplaced: false }
            && IsAbout(placed, asked, action)
            && (place.Vault is null || string.Equals(place.Vault, _map.Vault, StringComparison.Ordinal))
            && (!place.InSight || asked.IsShown)
            && (place.Item is null || string.Equals(place.Item, item.Id, StringComparison.Ordinal))
            && (place.Field is null || (isNever ? field.IsUnderBlockOf(place.Field) : field == place.Field))
            && (place.Folder is null || item.Folders.Contains(place.Folder, StringComparer.Ordinal) || placed.Held.Contains((item.Id, asked.Stage)))
            && (place.Pattern is null || (placed.Pattern is { } pattern && item.Name is { } name && IsReached(pattern.Reach(name, item.Tags), field, isNever)))
            && (place.Stages is not { } kind || (asked.Stage is not null && IsOf(kind, asked.Stage)))
            && (place.Project is null || IsNamed(place, asked.Stage) || placed.Held.Contains((item.Id, asked.Stage)));
    }

    /// <summary>Whether what a pattern reaches of an item covers a field; a never takes the whole item.</summary>
    private static bool IsReached(ExposureReach reach, RequestSubject field, bool isNever) =>
        reach == ExposureReach.Entry
        || (reach == ExposureReach.ProjectFields && (isNever || (!field.IsAttachment && EntryExposure.Permits(reach, field.Name))));

    private bool IsOf(StageKind kind, KeyStage stage) =>
        kind == StageKind.Any
        || (EnvProfileNames.IsProtected(stage.Stage) || Sentences.ProductionStages.Contains(stage.Stage, StringComparer.Ordinal)) == (kind == StageKind.Production);

    private static bool IsNamed(AccessPlace place, KeyStage? stage) =>
        stage is not null
        && string.Equals(place.Project, stage.Project, StringComparison.Ordinal)
        && (place.Stage is null || string.Equals(place.Stage, stage.Stage, StringComparison.Ordinal));

    /// <summary>
    /// Whether everything one sentence is about lies within the other, both covering the request: an item is inside the project, stage,
    /// folder and vault it is in now, a project inside its vault, and a field inside its kind.
    /// </summary>
    private bool IsWithin(PlacedSentence inner, PlacedSentence outer, Case asked)
    {
        var (small, wide) = (inner.Place, outer.Place);
        var here = (asked.Item.Id, asked.Stage);

        // One whose place is gone still answers for its items, which only a sentence about the item itself takes from it.
        if (inner.State == PlaceState.Unknown || inner.IsLost || inner.Held.Contains(here) || (small.Item is null && outer.Held.Contains(here))
            || (wide.Item is not null && small.Item is null)
            || (wide.Field is not null && small.Field != wide.Field)
            || (outer.Kind is not null && inner.Kind is null && (small.Field is null || wide.Field is not null)))
        {
            return false;
        }

        return small.Item is not null
            || ((wide.Vault is null || small.Vault is not null)
                && (!wide.InSight || small.InSight || small.IsPartOfAVault || (wide.Vault is null && small.Vault is not null))
                && (wide.Project is null || (small.Project is not null && string.Equals(small.Project, wide.Project, StringComparison.Ordinal)))
                && (wide.Stage is null || (small.Stage is not null && string.Equals(small.Stage, wide.Stage, StringComparison.Ordinal)))
                && (wide.Stages is not { } kind || IsOneOf(small, kind, asked.Stage))
                && (wide.Folder is null || (small.Folder is not null && Depth(small.Folder, asked) <= Depth(wide.Folder, asked)))
                && (wide.Pattern is null || string.Equals(wide.Pattern, small.Pattern, StringComparison.Ordinal)));
    }

    private bool IsOneOf(AccessPlace place, StageKind kind, KeyStage? stage) =>
        kind == StageKind.Any ? place.Project is not null || place.Stages is not null
        : place.Stages == kind || (place.Stage is not null && stage is not null && IsOf(kind, stage));

    private static int Depth(string folder, Case asked) =>
        asked.Item.Folders.TakeWhile(held => !string.Equals(held, folder, StringComparison.Ordinal)).Count();

    private bool IsMoreExact(PlacedSentence one, PlacedSentence other, Case asked) =>
        IsNarrower(one, other, asked) && !IsNarrower(other, one, asked);

    private bool IsNarrower(PlacedSentence one, PlacedSentence other, Case asked) =>
        (other.Sentence.Who.Kind == AskerKind.AllAgents || one.Sentence.Who.Kind != AskerKind.AllAgents)
        && (one.Actions & ~other.Actions) == 0
        && IsWithin(one, other, asked);
}
