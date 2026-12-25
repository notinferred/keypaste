namespace Keypaste.Core.Agents;

/// <summary>
/// An agent's page, or the page of all agents, read from the sentences and answered by the engine: every row's answer is what a request
/// there would get for something it can see, and a change of a row gives back the sentences that make it so.
/// </summary>
/// <param name="reader">What decides.</param>
/// <param name="who">Whose page it is.</param>
/// <param name="isAlone">Whether it is the only agent, whose page then holds what all agents have as well.</param>
/// <param name="now">The time.</param>
/// <param name="itemName">An item's name by its UUID, or null where it is gone.</param>
public sealed class AgentAccessPage(IAccessReader reader, Who who, bool isAlone, DateTimeOffset now, Func<string, string?> itemName)
{
    // A project no vault has, whose environments are judged by kind alone, so a row for all of one kind says what a project without settings of its own gets.
    private const string _noProject = "keypaste-any-project";

    private (LinkedAccess? Of, LinkedAccess? All) _seeing;

    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType[] _privateKeys = [new(FieldType.PrivateKey), new(FieldType.Passkey)];

    /// <summary>What adding and changing items is made of, in the order it is shown.</summary>
    public static IReadOnlyList<AccessActions> Changes { get; } = [AccessActions.Make, AccessActions.Save, AccessActions.Edit, AccessActions.Replace, AccessActions.DeleteForever];

    /// <summary>Whose page it is.</summary>
    public Who Who => who;

    /// <summary>What can be used: each project or item with an answer of its own, then every other environment by kind, everything else, and what has to be named.</summary>
    /// <returns>The rows.</returns>
    public IReadOnlyList<AccessRow> CanUse() =>
    [
        .. Own(AccessActions.Use),
        General("Development", AccessActions.Use, StageKind.Development),
        General("Production", AccessActions.Use, StageKind.Production),
        General("Everything else", AccessActions.Use, null),
        General(SettingWords.PrivateKeys, AccessActions.Use, null, _privateKeys),
    ];

    /// <summary>One thing an agent may do besides using keys: the answer everywhere, then each place that has its own.</summary>
    /// <param name="action">Reading, or one of <see cref="Changes"/>.</param>
    /// <returns>The rows, the one for everywhere first.</returns>
    public IReadOnlyList<AccessRow> Doing(AccessActions action) => [General(NameOf(action), action, null), .. Own(action)];

    /// <summary>What is written for this agent alone, for a page beside that of all agents.</summary>
    /// <returns>The rows.</returns>
    public IReadOnlyList<AccessRow> Overrides() =>
    [
        .. Said().Select(sentence => Row(sentence, sentence.Actions.HasFlag(AccessActions.Use)
            ? Named(sentence)
            : [new Word(NameOf(OneOf(sentence.Actions))), .. IsWide(sentence.Place) ? [] : (IEnumerable<Word>)[new Word(" in "), .. SettingWords.Place(sentence.Place, itemName)]])),
    ];

    /// <summary>How many things this agent has that all agents don't.</summary>
    public int OverrideCount => Said().Count() + (HasOwnSight ? 1 : 0) + (HasOwnSuggest ? 1 : 0);

    /// <summary>Whether what it can see is set for it alone.</summary>
    public bool HasOwnSight => reader.Current.Sentences.Seen.Any(sentence => !sentence.IsDefault && !sentence.HasEnded && sentence.Who == who && IsHere(sentence.Place));

    /// <summary>Whether when it may suggest a setting is set for it alone.</summary>
    public bool HasOwnSuggest => reader.Current.Sentences.Suggestions.Any(sentence => sentence.Who == who);

    /// <summary>When it asks, by what the rows for everything say.</summary>
    /// <returns>Which of the four.</returns>
    public WhenItAsks When()
    {
        AccessRow[] stages = [General(string.Empty, AccessActions.Use, StageKind.Development), General(string.Empty, AccessActions.Use, StageKind.Production)];
        var rest = General(string.Empty, AccessActions.Use, null);
        return stages switch
        {
            [{ Answer: AccessRule.Allow, End: null }, { Answer: AccessRule.Allow, End: null }] when rest is { Answer: AccessRule.Allow, End: null } => WhenItAsks.Never,
            [{ AsksOnce: true }, { AsksOnce: true }] when rest.Answer == AccessRule.Ask => WhenItAsks.PerProject,
            [{ Answer: AccessRule.Ask, AsksOnce: false }, { Answer: AccessRule.Ask, AsksOnce: false }] when rest.Answer == AccessRule.Ask => WhenItAsks.EveryTime,
            _ => WhenItAsks.Picked,
        };
    }

    /// <summary>The sentences once it asks so for everything. What the person set for one project, folder or item stays, and so does what has to be named.</summary>
    /// <param name="when">When it is to ask; <see cref="WhenItAsks.Picked"/> changes nothing.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Ask(WhenItAsks when) => access =>
    {
        if (when == WhenItAsks.Picked)
        {
            return access.Sentences;
        }

        var kept = access.Sentences;

        foreach (var wide in access.Sentences.Access.Where(sentence => IsMine(sentence) && sentence.Kind is null && IsWide(sentence.Place)))
        {
            kept = Without(kept, wide, AccessActions.Use | AccessActions.Make);
        }

        AccessPlace vault = new() { Vault = access.Vault };
        return when switch
        {
            WhenItAsks.EveryTime => With(kept, AccessActions.Use, vault with { Stages = StageKind.Any }, AccessRule.Ask),
            WhenItAsks.Never => With(kept, AccessActions.Use | AccessActions.Make, vault with { InSight = true }, AccessRule.Allow),
            _ when who.Kind == AskerKind.Agent && !isAlone => With(With(kept, AccessActions.Use, vault with { Stages = StageKind.Development }, AccessRule.Ask), AccessActions.Use, vault with { Stages = StageKind.Production }, AccessRule.Ask),
            _ => kept,
        };

        AccessSentences With(AccessSentences sentences, AccessActions actions, AccessPlace place, AccessRule answer) =>
            reader.Read(sentences).With(new AccessSentence(AccessStatement.NewId(), Writer, actions, place, null, answer));
    };

    /// <summary>The sentences once a row has another answer. The answer always takes effect: where one for all agents would not, it is written for the agent.</summary>
    /// <param name="row">The row.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Answer(AccessRow row, AccessRule answer, AccessEnd? end) => access =>
    {
        ArgumentNullException.ThrowIfNull(row);
        var first = Written(access, row, row.For, answer, end);
        return row.For == who || AnswerOf(reader.Read(first), row) == answer ? first : Written(access, row, who, answer, end);
    };

    /// <summary>The sentences once a place has an answer of its own.</summary>
    /// <param name="place">The place.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="end">When it ends, or null for when the person removes it.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Add(AccessPlace place, AccessRule answer, AccessEnd? end) => access =>
        access.With(new AccessSentence(AccessStatement.NewId(), Writer, AccessActions.Use, place, null, answer) { End = end });

    /// <summary>The sentences once a row has no answer of its own: making secrets goes by using the project's keys again, and an agent by all agents.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The change.</returns>
    public static Func<LinkedAccess, AccessSentences> Remove(AccessRow row) => access => Cleared(access.Sentences, row, row.For);

    /// <summary>The sentences once it may suggest a setting then.</summary>
    /// <param name="when">When.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Suggest(SuggestWhen when) => access =>
    {
        var target = HasOwnSuggest ? who : Writer;
        return access.Sentences with { Suggestions = [.. access.Sentences.Suggestions.Where(sentence => sentence.Who != target), new SuggestSentence(AccessStatement.NewId(), target, when)] };
    };

    /// <summary>The sentences once it can see that and nothing else.</summary>
    /// <param name="seen">What it is to see.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> See(SeenChoice seen) => access =>
    {
        ArgumentNullException.ThrowIfNull(seen);
        return seen.Keep(access, HasOwnSight ? who : Writer, reader.Places, reader.Read);
    };

    /// <summary>The sentences once what this agent can see goes by all agents again.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowSight() => access =>
        access.Sentences with { Seen = [.. access.Sentences.Seen.Where(sentence => sentence.IsDefault || sentence.Who != who || !IsHere(sentence.Place))] };

    /// <summary>The sentences once when this agent may suggest a setting goes by all agents again.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowSuggest() => access =>
        access.Sentences with { Suggestions = [.. access.Sentences.Suggestions.Where(sentence => sentence.Who != who)] };

    /// <summary>What a page's changes are for, unless a row says otherwise: the only agent's page sets what all agents have.</summary>
    private Who Writer => isAlone ? Who.AllAgents : who;

    private AccessSentences Written(LinkedAccess access, AccessRow row, Who target, AccessRule answer, AccessEnd? end)
    {
        var cleared = Cleared(access.Sentences, row, target);

        if (answer == AccessRule.Ask && end is null && AnswerOf(reader.Read(cleared), row) == AccessRule.Ask && target.Kind == AskerKind.AllAgents)
        {
            return cleared;
        }

        // An answer with an end sets a lasting one aside, and that one holds again after.
        var kept = end is null ? cleared : access.Sentences;
        IEnumerable<RuledType?> kinds = row.Kinds.Count == 0 ? [null] : row.Kinds.Cast<RuledType?>();
        return kinds.Aggregate(kept, (sentences, kind) => reader.Read(sentences).With(new AccessSentence(AccessStatement.NewId(), target, row.Actions, row.Place, kind, answer) { End = end }));
    }

    private static AccessSentences Cleared(AccessSentences sentences, AccessRow row, Who target) => sentences.Access
        .Where(sentence => !sentence.IsDefault && sentence.Who == target && IsSame(sentence.Place, row.Place) && (sentence.Kind is { } kind ? row.Kinds.Contains(kind) : row.Kinds.Count == 0))
        .Aggregate(sentences, (kept, sentence) => Without(kept, sentence, row.Actions.HasFlag(AccessActions.Use) && sentence.Actions.HasFlag(AccessActions.Use) ? row.Actions | AccessActions.Make : row.Actions));

    private static AccessSentences Without(AccessSentences sentences, AccessSentence one, AccessActions actions) => sentences with
    {
        Access =
        [
            .. sentences.Access.Select(sentence => sentence.Id == one.Id ? sentence with { Actions = sentence.Actions & ~actions } : sentence)
                .Where(sentence => sentence.Actions != AccessActions.None),
        ],
    };

    private AccessRule AnswerOf(LinkedAccess access, AccessRow row) => LinkedAccess.Strictest(Probes(access, row.Actions, row.Place, row.Kinds)).Answer;

    private AccessRow General(string name, AccessActions action, StageKind? stages, params RuledType[] kinds)
    {
        var access = reader.Current;
        AccessPlace place = new() { Vault = access.Vault, Stages = stages, InSight = stages is null };
        var decided = LinkedAccess.Strictest(Probes(access, action, place, kinds));
        var by = access.Sentences.Access.FirstOrDefault(sentence => sentence.Id == decided.By);
        var follows = action == AccessActions.Make && (by is null or { IsDefault: true } || by.Actions.HasFlag(AccessActions.Use));
        return new AccessRow([new Word(name)], action, place, kinds, isAlone && by is { IsDefault: false } ? by.Who : Writer, decided.Answer)
        {
            AsksOnce = action == AccessActions.Use && stages is not null && decided.Answer == AccessRule.Ask && by is not { IsDefault: false, Place.Stages: StageKind.Any },
            FollowsUse = follows,
            End = by?.End,
            IsOwn = by is { IsDefault: false },
        };
    }

    // What the engine answers for a value nobody set anything exact for. What an environment says for using keys has a row of its own, so the rows for everything leave it out.
    private IEnumerable<AccessDecision> Probes(LinkedAccess access, AccessActions actions, AccessPlace place, IReadOnlyList<RuledType> kinds)
    {
        var action = actions.HasFlag(AccessActions.Use) ? AccessActions.Commands : OneOf(actions);
        IEnumerable<RuledType> held = kinds.Count == 0 ? [_secret] : kinds;

        if (place.Item is { } item)
        {
            return held.Select(kind => access.Request(who, action, item, place.Field ?? RequestSubject.OfField("password"), kind)).OfType<AccessRequest>().Select(request => request.Decide(now));
        }

        IEnumerable<string?> tags = place switch
        {
            { Project: { } project, Stage: { } stage } => [Tag(reader.Places.FirstOrDefault(known => known.ProjectId == project && known.EnvironmentId == stage))],
            { Project: { } project } => reader.Places.Where(known => known.ProjectId == project).Select(Tag),
            { Stages: StageKind.Development } => [Any("dev")],
            { Stages: StageKind.Production } => [Any("production")],
            { Stages: StageKind.Any } => [Any("dev"), Any("production")],
            { InSight: true } when actions.HasFlag(AccessActions.Use) => [null],
            _ => [null, Any("dev"), Any("production")],
        };
        IReadOnlyList<string> folders = place.Folder is { } folder ? [folder] : [];
        var deciding = place.InSight ? Seeing(access) : access;
        return
        [
            .. from tag in tags
               from kind in held
               select deciding.RequestForNewItem(who, action, RequestSubject.OfField("password"), kind, tag is null ? [] : [tag], folders).Decide(now),
        ];

        static string Any(string environment) => ProjectTag.TryFor(_noProject, environment, out var tag, out _) ? tag : throw new InvalidOperationException("the project's name is one");

        static string? Tag(AskedPlace? place) => place is { Tags: [var tag, ..] } ? tag : null;
    }

    // A row for everything it can see is judged as if it saw everything: outside that it asks by describing what it needs, whatever the row says.
    private LinkedAccess Seeing(LinkedAccess access)
    {
        if (!ReferenceEquals(_seeing.Of, access))
        {
            SightSentence all = new(AccessStatement.NewId(), who, new AccessPlace { Vault = access.Vault }, Sight.Shown);
            _seeing = (access, reader.Read(access.Sentences with { Seen = [all] }));
        }

        return _seeing.All!;
    }

    private IEnumerable<AccessRow> Own(AccessActions action) => Said()
        .Where(sentence => !IsWide(sentence.Place) && (action == AccessActions.Use ? (sentence.Actions & AccessActions.Use) != 0 : (sentence.Actions & (action | AccessActions.Use)) == action))
        .Select(sentence => Row(sentence, Named(sentence)));

    private static AccessRow Row(AccessSentence sentence, IReadOnlyList<Word> name) =>
        new(name, sentence.Actions, sentence.Place, sentence.Kind is { } kind ? [kind] : [], sentence.Who, sentence.Answer) { End = sentence.End, IsOwn = true };

    private IReadOnlyList<Word> Named(AccessSentence sentence) => sentence switch
    {
        { Kind: { } kind, Place: var place } when IsWide(place) => [new Word(kind.Token == _privateKeys[1].Token ? "Passkeys" : kind.Token == _privateKeys[0].Token ? "Private keys" : kind.Token)],
        { Place: { Stages: StageKind.Development } } => [new Word("Development")],
        { Place: { Stages: StageKind.Production } } => [new Word("Production")],
        _ => SettingWords.Place(sentence.Place, itemName),
    };

    // One with an end sets a lasting one for the same aside while it holds, so only what decides now is a row.
    private IEnumerable<AccessSentence> Said()
    {
        List<AccessSentence> mine = [.. reader.Current.Sentences.Access.Where(IsMine)];
        return mine
            .Select(sentence => sentence.End is not null ? sentence : sentence with
            {
                Actions = mine.Where(other => other.End is not null && other.Who == sentence.Who && other.Kind == sentence.Kind && IsSame(other.Place, sentence.Place))
                    .Aggregate(sentence.Actions, (left, other) => left & ~other.Actions),
            })
            .Where(sentence => sentence.Actions != AccessActions.None);
    }

    private bool IsMine(AccessSentence sentence) =>
        !sentence.IsDefault && !sentence.HasEnded && sentence.End?.HasPassed(now) != true && IsHere(sentence.Place) && (sentence.Who == who || (isAlone && sentence.Who == Who.AllAgents));

    private bool IsHere(AccessPlace place) => place.Vault is null || string.Equals(place.Vault, reader.Current.Vault, StringComparison.Ordinal);

    private static bool IsWide(AccessPlace place) => place is { Project: null, Names: null, Folder: null, Item: null, Pattern: null };

    private static bool IsSame(AccessPlace one, AccessPlace other) =>
        one.InSight == other.InSight && one.Project == other.Project && one.Stage == other.Stage && one.Stages == other.Stages
        && one.Folder == other.Folder && one.Item == other.Item && Equals(one.Field, other.Field) && one.Pattern == other.Pattern;

    private static string NameOf(AccessActions action) => action == AccessActions.Read ? "Read values into the conversation" : SettingWords.Action(action);

    private static AccessActions OneOf(AccessActions actions) =>
        (actions & AccessActions.Use) != 0 ? AccessActions.Use : new[] { AccessActions.Read }.Concat(Changes).First(action => actions.HasFlag(action));
}
