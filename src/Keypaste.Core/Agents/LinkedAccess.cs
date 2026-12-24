using System.Numerics;

namespace Keypaste.Core.Agents;

/// <summary>Whether a sentence's place was found in the open vault.</summary>
public enum PlaceState
{
    /// <summary>It was, by an ID where it has one.</summary>
    Linked = 0,

    /// <summary>It names a project or stage no record gives an ID yet, so it goes by the name.</summary>
    NotLinked = 1,

    /// <summary>An ask or never whose project or stage is gone, is another one now, or has items under a former name: it still covers them.</summary>
    Held = 2,

    /// <summary>An ask or never of which nothing was found: until the person looks at it, no request it could be about goes unasked.</summary>
    Unknown = 3,

    /// <summary>The place isn't in the vault, so the sentence covers nothing.</summary>
    Missing = 4,

    /// <summary>The place a yes was given for is gone, and another under the same name doesn't bring it back.</summary>
    Ended = 5,
}

/// <summary>A sentence the person should look at.</summary>
/// <param name="Id">The sentence's ID.</param>
/// <param name="State">What became of its place.</param>
public sealed record AccessAttention(string Id, PlaceState State);

/// <summary>A sentence and where its place is now.</summary>
internal sealed record PlacedSentence(AccessStatement Sentence, PlaceState State, PlaceLink? Link)
{
    /// <summary>The place's pattern, read.</summary>
    internal EntryExposure? Pattern { get; init; }

    /// <summary>Whether <see cref="PlaceLink.Held"/> covers its items in any stage, as when the whole project is gone.</summary>
    internal bool HoldsInEveryStage { get; init; }

    /// <summary>The items an ask or never covers under a name its place had before, each with the project and stage it is there in; an empty item is one to be made.</summary>
    internal IReadOnlySet<(string Item, KeyStage Stage)> Former { get; init; } = new HashSet<(string, KeyStage)>();

    /// <summary>What to tell the person: an item under a former name is worth a look even while the place itself is found.</summary>
    internal PlaceState Shown => Former.Count > 0 && State is (PlaceState.Linked or PlaceState.NotLinked) ? PlaceState.Held : State;

    internal AccessActions Actions => Sentence is AccessSentence access ? access.Actions : AccessActions.None;

    internal RuledType? Kind => (Sentence as AccessSentence)?.Kind;

    /// <summary>The sentence's answer; what an agent sees is weighed alike, from shown to never, though nobody is asked about it.</summary>
    internal AccessRule Answer => Sentence switch
    {
        AccessSentence access => access.Answer,
        SightSentence { Sight: Sight.Shown } => AccessRule.Allow,
        SightSentence { Sight: Sight.Never } => AccessRule.Block,
        _ => AccessRule.Ask,
    };
}

/// <summary>
/// What sentences answer in the vault they were followed in. Every request gets one answer, and the order the sentences are in never
/// changes it.
/// </summary>
/// <remarks>
/// <para>A key is judged by the stage it is asked for in, and by every stage it is in when none is named, the strictest answer deciding.</para>
/// <para>What the person wrote beats a default. An agent's own sentence beats one for all agents, except a never for all agents that the
/// agent's sentence names neither the place of nor one inside it. A more exact sentence beats a wider one, and of those left the
/// strictest decides.</para>
/// <para>A yes or an ask covers a setup key, private key or passkey only by naming that kind, so an answer about a one-time code never
/// reaches its setup key. A never always covers them.</para>
/// </remarks>
public sealed class LinkedAccess
{
    private readonly string _vault;
    private readonly IReadOnlyList<PlacedSentence> _access;
    private readonly IReadOnlyList<PlacedSentence> _seen;

    internal LinkedAccess(string vault, AccessSentences sentences, IReadOnlyList<PlacedSentence> access, IReadOnlyList<PlacedSentence> seen)
    {
        _vault = vault;
        Sentences = sentences;
        _access = access;
        _seen = seen;
    }

    /// <summary>The sentences to keep, with what following them found.</summary>
    public AccessSentences Sentences { get; }

    /// <summary>The sentences the person should look at.</summary>
    public IReadOnlyList<AccessAttention> Attention =>
        [.. _access.Concat(_seen).Where(placed => placed.Shown is not (PlaceState.Linked or PlaceState.NotLinked)).Select(placed => new AccessAttention(placed.Sentence.Id, placed.Shown))];

    /// <summary>The state of each sentence's place, by the sentence's ID.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The state, or null when no sentence has the ID.</returns>
    public PlaceState? StateOf(string id) => _access.Concat(_seen).FirstOrDefault(placed => string.Equals(placed.Sentence.Id, id, StringComparison.Ordinal))?.Shown;

    /// <summary>The answer to a request.</summary>
    /// <param name="request">The request.</param>
    /// <returns>The answer; <see cref="AccessRule.Block"/> where no sentence covers it.</returns>
    /// <exception cref="ArgumentException">It is about another vault, or not about one action.</exception>
    public AccessDecision Decide(AccessRequest request)
    {
        Check(request);

        return !BitOperations.IsPow2((int)request.Action)
            ? throw new ArgumentException("a request is about one action", nameof(request))
            : Strictest(request.JudgedIn.Select(stage => DecideIn(request, stage)));
    }

    /// <summary>One answer to several requests made together, such as each key of a command or each field of an item to be moved.</summary>
    /// <param name="requests">The requests.</param>
    /// <returns>The strictest of their answers; <see cref="AccessRule.Block"/> for none.</returns>
    public AccessDecision Decide(IEnumerable<AccessRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return Strictest(requests.Select(request => Decide(request)));
    }

    /// <summary>How much of a field's item an agent knows, whatever it asks to do: the most any stage judged shows, unless every one says never.</summary>
    /// <param name="request">The request; its action and kind are ignored.</param>
    /// <returns>How much, and the deciding sentence's ID.</returns>
    /// <exception cref="ArgumentException">It is about another vault.</exception>
    public (Sight Sight, string? By) Sees(AccessRequest request)
    {
        Check(request);

        var most = request.JudgedIn.Select(stage => SeesIn(request, stage)).OrderBy(seen => DecidedRule.Strictness(seen.Answer)).ThenBy(seen => seen.By, StringComparer.Ordinal).First();
        return (most.Answer switch { AccessRule.Allow => Sight.Shown, AccessRule.Block => Sight.Never, _ => Sight.Unlisted }, most.By);
    }

    /// <summary>When an agent may suggest a setting: by its own sentence, then all agents', then once the person brought it up.</summary>
    /// <param name="agent">The agent's name, or null when it has none.</param>
    /// <returns>When, and the deciding sentence's ID.</returns>
    public (SuggestWhen When, string? By) Suggests(string? agent)
    {
        var decided = Sentences.Suggestions
            .Where(sentence => sentence.Agent is null || string.Equals(sentence.Agent, agent, StringComparison.Ordinal))
            .OrderBy(sentence => sentence.Agent is null)
            .ThenBy(sentence => sentence.When switch { SuggestWhen.Never => 0, SuggestWhen.BroughtUp => 1, _ => 2 })
            .ThenBy(sentence => sentence.Id, StringComparer.Ordinal)
            .FirstOrDefault();

        return (decided?.When ?? SuggestWhen.BroughtUp, decided?.Id);
    }

    private void Check(AccessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!string.Equals(request.Vault, _vault, StringComparison.Ordinal))
        {
            throw new ArgumentException("the request is about another vault than the sentences were followed in", nameof(request));
        }
    }

    private AccessDecision SeesIn(AccessRequest request, KeyStage? stage)
    {
        // None names a kind, and any kind that must be named would hide what is shown.
        var asked = request with { Kind = new RuledType(FieldType.Text) };
        return Asked(_seen, Among(_seen, asked, stage, AccessActions.None) ?? new AccessDecision(AccessRule.Ask, null), asked, AccessActions.None);
    }

    private AccessDecision DecideIn(AccessRequest request, KeyStage? stage) =>
        SeesIn(request, stage) is { Answer: AccessRule.Block } unseen ? unseen : Decide(request, stage, request.Action);

    private AccessDecision Decide(AccessRequest request, KeyStage? stage, AccessActions action)
    {
        // Commands have always needed a name, which is what the person switches them on for.
        if ((action & AccessActions.Use) != 0 && !AgentNames.IsNamed(request.Agent))
        {
            return new AccessDecision(AccessRule.Block, null);
        }

        var decided = action == AccessActions.Make && FollowsUse(request, stage) is { } followed
            ? followed
            : Among(_access, request, stage, action) ?? new AccessDecision(AccessRule.Block, null);

        return Asked(_access, decided, request, action);
    }

    /// <summary>
    /// The answer for using the stage's keys, which making one there takes unless a sentence about making says otherwise. All agents'
    /// sentence about making says nothing for an agent whose own sentences are about using, except where it is a never.
    /// </summary>
    private AccessDecision? FollowsUse(AccessRequest request, KeyStage? stage)
    {
        List<PlacedSentence> making = [.. _access.Where(placed => Covers(placed, request, stage, AccessActions.Make))];
        var isOwnUse = _access.Any(placed => placed.Sentence is { Agent: not null, IsDefault: false } && (Covers(placed, request, stage, AccessActions.Commands) || Covers(placed, request, stage, AccessActions.WebRequests)));

        if (making.Count > 0 && (making.Exists(placed => placed.Sentence.Agent is not null) || !isOwnUse))
        {
            return null;
        }

        return Strictest(
        [
            Decide(request, stage, AccessActions.Commands),
            Decide(request, stage, AccessActions.WebRequests),
            .. making.Where(placed => placed.Answer == AccessRule.Block).Select(placed => new AccessDecision(AccessRule.Block, placed.Sentence.Id)),
        ]);
    }

    /// <summary>A yes, or an ask in its place while a sentence that could forbid it can't be found (<see cref="PlaceState.Unknown"/>).</summary>
    private static AccessDecision Asked(IReadOnlyList<PlacedSentence> sentences, AccessDecision decided, AccessRequest request, AccessActions action) =>
        decided.Answer == AccessRule.Allow
        && sentences.Where(placed => placed.State == PlaceState.Unknown && placed.Answer != AccessRule.Allow && IsAbout(placed, request, action)).MinBy(placed => placed.Sentence.Id, StringComparer.Ordinal) is { } unknown
            ? new AccessDecision(AccessRule.Ask, unknown.Sentence.Id)
            : decided;

    private static AccessDecision Strictest(IEnumerable<AccessDecision> decisions) =>
        decisions.OrderByDescending(decision => DecidedRule.Strictness(decision.Answer)).ThenBy(decision => decision.By, StringComparer.Ordinal).FirstOrDefault()
        ?? new AccessDecision(AccessRule.Block, null);

    private static AccessDecision? Among(IReadOnlyList<PlacedSentence> sentences, AccessRequest request, KeyStage? stage, AccessActions action)
    {
        List<PlacedSentence> covering = [.. sentences.Where(placed => Covers(placed, request, stage, action))];

        if (covering.Exists(placed => !placed.Sentence.IsDefault))
        {
            covering.RemoveAll(placed => placed.Sentence.IsDefault);
        }

        List<PlacedSentence> own = [.. covering.Where(placed => placed.Sentence.Agent is not null)];

        if (own.Count > 0)
        {
            covering = [.. own, .. covering.Where(placed => placed is { Sentence.Agent: null, Answer: AccessRule.Block } && !own.Exists(mine => IsWithin(mine, placed, request, stage)))];
        }

        return covering.Count == 0
            ? null
            : Strictest(covering.Where(placed => !covering.Exists(other => IsMoreExact(other, placed, request, stage))).Select(placed => new AccessDecision(placed.Answer, placed.Sentence.Id)));
    }

    /// <summary>Whether a sentence is about the request's agent, action and kind of value, wherever it applies.</summary>
    private static bool IsAbout(PlacedSentence placed, AccessRequest request, AccessActions action) =>
        (placed.Sentence.Agent is null || string.Equals(placed.Sentence.Agent, request.Agent, StringComparison.Ordinal))
        && (placed.Actions & action) == action
        && (placed.Kind is { } kind ? kind == request.Kind : placed.Answer == AccessRule.Block || !request.Kind.NamedOnly);

    private static bool Covers(PlacedSentence placed, AccessRequest request, KeyStage? stage, AccessActions action)
    {
        var place = placed.Sentence.Place;
        var isNever = placed.Answer == AccessRule.Block;

        return placed.State is not (PlaceState.Missing or PlaceState.Ended)
            && IsAbout(placed, request, action)
            && (place.Vault is null || string.Equals(place.Vault, request.Vault, StringComparison.Ordinal))
            && (place.Item is null || string.Equals(place.Item, request.Item, StringComparison.OrdinalIgnoreCase))
            && (place.Field is null || (isNever ? request.Field.IsUnderBlockOf(place.Field) : request.Field == place.Field))
            && (place.Folder is null || request.Folders.Contains(place.Folder, StringComparer.OrdinalIgnoreCase))
            && (place.Pattern is null || (placed.Pattern is { } pattern && request.Name is { } name && IsReached(pattern.Reach(name, request.Tags), request.Field, isNever)))
            && (place.Stages is not { } kind || (stage is not null && IsOf(kind, stage)))
            && (place.Project is null || (placed.Link is { } link && (IsNamed(link, stage) || IsHeld(placed, link, request, stage) || (stage is not null && placed.Former.Contains((request.Item?.ToLowerInvariant() ?? string.Empty, stage))))));
    }

    /// <summary>Whether what a pattern reaches of an item covers a field; a never takes the whole item.</summary>
    private static bool IsReached(ExposureReach reach, RequestSubject field, bool isNever) =>
        reach == ExposureReach.Entry
        || (reach == ExposureReach.ProjectFields && (isNever || (!field.IsAttachment && EntryExposure.Permits(reach, field.Name))));

    private static bool IsOf(StageKind kind, KeyStage stage) => kind == StageKind.Any || stage.IsProduction == (kind == StageKind.Production);

    private static bool IsNamed(PlaceLink link, KeyStage? stage) =>
        stage is not null
        && string.Equals(link.Project, stage.Project, StringComparison.Ordinal)
        && (link.Stage is null || string.Equals(link.Stage, stage.Stage, StringComparison.Ordinal));

    /// <summary>
    /// Whether an ask or never covers an item its place had before. One about a stage covers it only in a stage of that project that wasn't
    /// there then, which may be the stage under a new name, so it never follows a key into the project's other stages.
    /// </summary>
    private static bool IsHeld(PlacedSentence placed, PlaceLink link, AccessRequest request, KeyStage? stage) =>
        request.Item is not null
        && link.Held.Contains(request.Item, StringComparer.OrdinalIgnoreCase)
        && (placed.HoldsInEveryStage
            || (stage is not null && string.Equals(link.Project, stage.Project, StringComparison.Ordinal) && !link.KnownStages.Contains(stage.Stage, StringComparer.Ordinal)));

    /// <summary>
    /// Whether everything one sentence is about lies within the other, both covering the request: an item is inside the project, stage,
    /// folder and vault it is in now, a project inside its vault, and a field inside its kind.
    /// </summary>
    private static bool IsWithin(PlacedSentence inner, PlacedSentence outer, AccessRequest request, KeyStage? stage)
    {
        var (small, wide) = (inner.Sentence.Place, outer.Sentence.Place);

        // One whose place is gone still answers for its items, but sets nothing aside.
        if (inner.State is PlaceState.Held or PlaceState.Unknown
            || (wide.Item is not null && small.Item is null)
            || (wide.Field is not null && small.Field is null)
            || (outer.Kind is not null && inner.Kind is null && small.Field is null))
        {
            return false;
        }

        return small.Item is not null
            || ((wide.Vault is null || small.Vault is not null)
                && (wide.Project is null || (small.Project is not null && string.Equals(inner.Link!.Project, outer.Link!.Project, StringComparison.Ordinal)))
                && (wide.Stage is null || (small.Stage is not null && string.Equals(inner.Link!.Stage, outer.Link!.Stage, StringComparison.Ordinal)))
                && (wide.Stages is not { } kind || IsOneOf(small, kind, stage))
                && (wide.Folder is null || (small.Folder is not null && Depth(small.Folder, request) <= Depth(wide.Folder, request)))
                && (wide.Pattern is null || string.Equals(wide.Pattern, small.Pattern, StringComparison.Ordinal)));
    }

    private static bool IsOneOf(AccessPlace place, StageKind kind, KeyStage? stage) =>
        kind == StageKind.Any ? place.Project is not null || place.Stages is not null
        : place.Stages == kind || (place.Stage is not null && stage is not null && IsOf(kind, stage));

    private static int Depth(string folder, AccessRequest request) =>
        request.Folders.TakeWhile(held => !string.Equals(held, folder, StringComparison.OrdinalIgnoreCase)).Count();

    private static bool IsMoreExact(PlacedSentence one, PlacedSentence other, AccessRequest request, KeyStage? stage) =>
        IsNarrower(one, other, request, stage) && !IsNarrower(other, one, request, stage);

    private static bool IsNarrower(PlacedSentence one, PlacedSentence other, AccessRequest request, KeyStage? stage) =>
        (other.Sentence.Agent is null || one.Sentence.Agent is not null)
        && (one.Actions & ~other.Actions) == 0
        && IsWithin(one, other, request, stage);
}
