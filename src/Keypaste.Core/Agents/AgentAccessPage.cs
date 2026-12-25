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
        .. from sentence in Said()
           from action in new[] { AccessActions.Use, AccessActions.Read }.Concat(Changes)
           where Holds(sentence, action)
           select Row(sentence, action, action == AccessActions.Use ? Named(sentence)
               : [new Word(NameOf(action)), .. IsWide(sentence.Place) && sentence is { Kind: null, Place.Stages: null } ? [] : (IEnumerable<Word>)[new Word(" in "), .. Named(sentence)]]),
    ];

    /// <summary>How many things this agent has that all agents don't.</summary>
    public int OverrideCount => Overrides().Count + (HasOwnSight ? 1 : 0) + (HasOwnSuggest ? 1 : 0);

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
        return row.For == who || HeldAt(reader.Read(first), row, answer).Answer == answer ? first : Written(access, row, who, answer, end);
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

        if (answer == AccessRule.Ask && end is null && HeldAt(reader.Read(cleared), row, answer) is { Answer: AccessRule.Ask } && target.Kind == AskerKind.AllAgents)
        {
            return OthersKept(access, row, cleared, target);
        }

        // An answer with an end sets a lasting one aside, and that one holds again after, unless it says the same and the end would be none.
        var kept = end is null ? cleared : Cleared(access.Sentences, row, target, answer);
        IEnumerable<RuledType?> kinds = row.Kinds.Count == 0 ? [null] : row.Kinds.Cast<RuledType?>();
        var written = kinds.Aggregate(kept, (sentences, kind) => reader.Read(sentences).With(new AccessSentence(AccessStatement.NewId(), target, row.Actions, row.Place, kind, answer) { End = end }));
        return OthersKept(access, row, written, target);
    }

    // What the page says of anything more exact stays: the engine lets a sentence about more actions give way to a wider one about fewer, so one
    // that would is written again for this action alone. What everything else gets also reaches the environments and what has to be named, where
    // nothing is said of them, so what their rows say is written down as it was.
    private AccessSentences OthersKept(LinkedAccess before, AccessRow row, AccessSentences after, Who target)
    {
        AccessPlace vault = new() { Vault = before.Vault };
        var isEverythingElse = row is { Actions: AccessActions.Use, Place: { InSight: true }, Kinds.Count: 0 };

        if (isEverythingElse)
        {
            after = _privateKeys.Aggregate(after, (sentences, kind) => Kept(sentences, target, AccessActions.Use, vault with { InSight = true }, [kind]));
            after = new[] { StageKind.Development, StageKind.Production }.Aggregate(after, (sentences, stages) => KeptUse(sentences, vault with { Stages = stages }));
        }

        after = before.Sentences.Access
            .Where(sentence => IsMine(sentence) && Holds(sentence, row.Actions) && Exactness(sentence.Place) > Exactness(row.Place))
            .Aggregate(after, (sentences, sentence) => Kept(sentences, sentence.Who, row.Actions, sentence.Place, sentence.Kind is { } kind ? [kind] : []));

        return isEverythingElse
            ? reader.Places.Aggregate(after, (sentences, place) => KeptUse(sentences, vault with { Project = place.ProjectId, Stage = place.EnvironmentId, Names = new ProjectNames(place.Project, place.Environment) }))
            : after;

        AccessSentences KeptUse(AccessSentences sentences, AccessPlace place) =>
            Kept(Kept(sentences, target, AccessActions.Use, place, []), target, AccessActions.Make, place, []);

        AccessSentences Kept(AccessSentences sentences, Who by, AccessActions action, AccessPlace place, IReadOnlyList<RuledType> kinds)
        {
            var was = HeldAt(before, action, place, kinds, null);
            var read = reader.Read(sentences);
            var held = HeldAt(read, action, place, kinds, null);
            return (held.Answer, held.Except) == (was.Answer, was.Except) ? sentences
                : read.With(new AccessSentence(AccessStatement.NewId(), by, action, place, kinds.Count == 0 ? null : kinds[0], was.Answer) { End = before.Sentences.Access.FirstOrDefault(sentence => sentence.Id == was.By)?.End });
        }
    }

    private static int Exactness(AccessPlace place) => place switch
    {
        { Item: not null } => 3,
        { Folder: not null } or { Stage: not null } => 2,
        { Project: not null } or { Stages: not null } => 1,
        _ => 0,
    };

    // A yes or an ask for using keys takes making them with it, which goes by using them; a never on making stays until its own row is changed.
    private static AccessSentences Cleared(AccessSentences sentences, AccessRow row, Who target, AccessRule? only = null) => sentences.Access
        .Where(sentence => !sentence.IsDefault && sentence.Who == target && (only is null || sentence.Answer == only) && IsSame(sentence.Place, row.Place) && (sentence.Kind is { } kind ? row.Kinds.Contains(kind) : row.Kinds.Count == 0))
        .Aggregate(sentences, (kept, sentence) => Without(kept, sentence, row.Actions == AccessActions.Use && (sentence.Actions & AccessActions.Use) != 0 && sentence.Answer != AccessRule.Block ? row.Actions | AccessActions.Make : row.Actions));

    private static AccessSentences Without(AccessSentences sentences, AccessSentence one, AccessActions actions) => sentences with
    {
        Access =
        [
            .. sentences.Access.Select(sentence => sentence.Id == one.Id ? sentence with { Actions = sentence.Actions & ~actions } : sentence)
                .Where(sentence => sentence.Actions != AccessActions.None),
        ],
    };

    private AccessRow General(string name, AccessActions action, StageKind? stages, params RuledType[] kinds)
    {
        var access = reader.Current;
        AccessPlace place = new() { Vault = access.Vault, Stages = stages, InSight = stages is null };
        var decided = HeldAt(access, action, place, kinds, null);
        var by = access.Sentences.Access.FirstOrDefault(sentence => sentence.Id == decided.By);
        var follows = action == AccessActions.Make && (by is null or { IsDefault: true } || by.Actions.HasFlag(AccessActions.Use)) && MakingFollows(access, place);
        return new AccessRow([new Word(name)], action, place, kinds, isAlone && by is { IsDefault: false } ? by.Who : Writer, decided.Answer)
        {
            AsksOnce = action == AccessActions.Use && stages is not null && decided.Answer == AccessRule.Ask && by is not { IsDefault: false, Place.Stages: StageKind.Any },
            FollowsUse = follows,
            End = by?.End,
            Except = follows ? string.Empty : decided.Except,
            IsOwn = by is { IsDefault: false },
        };
    }

    private Held HeldAt(LinkedAccess access, AccessRow row, AccessRule said) => HeldAt(access, row.Actions, row.Place, row.Kinds, said);

    // What the engine answers in each part of a place for a value nobody set anything exact for. The row says what was said where that holds, or
    // what its first part gets, and names every part that gets something else; where nothing gets what was said, it says the strictest.
    // Everything else is what is in no project, since the environments have rows of their own.
    private Held HeldAt(LinkedAccess access, AccessActions actions, AccessPlace place, IReadOnlyList<RuledType> kinds, AccessRule? said)
    {
        // A pattern is about names, and an item that is gone about nothing, so neither can be asked about here.
        if (place.Pattern is not null || (place.Item is { } gone && access.Request(who, AccessActions.Commands, gone, "password", _secret) is null))
        {
            return new Held(said ?? AccessRule.Ask, string.Empty, null);
        }

        List<RuledType> ruled = kinds.Count > 0 ? [] : [.. access.Sentences.Access.Where(sentence => sentence.Kind is { NamedOnly: false } && !sentence.HasEnded && sentence.Who.Includes(who) && IsHere(sentence.Place)).Select(sentence => sentence.Kind!.Value).Distinct()];
        IReadOnlyList<RuledType> asked = kinds.Count > 0 ? kinds : [RuledType.All.Where(kind => !kind.NamedOnly).OrderBy(kind => kind != _secret).FirstOrDefault(kind => !ruled.Contains(kind), _secret)];
        List<(string Name, string? Tag, AccessDecision Decided)> parts = [.. PartsOf(place)
            .Where(part => part.Tag is null || !place.InSight || actions != AccessActions.Use || kinds.Count > 0)
            .Select(part => (part.Name, part.Tag, Decided(part.Tag, asked)))];

        if (parts.Count == 0)
        {
            return new Held(said ?? AccessRule.Ask, string.Empty, null);
        }

        var answer = said is { } wanted && parts.Exists(part => part.Decided.Answer == wanted) ? wanted
            : said is null ? parts[0].Decided.Answer
            : LinkedAccess.Strictest(parts.Select(part => part.Decided)).Answer;
        var same = parts.Where(part => part.Decided.Answer == answer).ToList();
        List<string> others = [.. parts.Where(part => part.Decided.Answer != answer).Select(part => part.Name), .. OtherKinds().Select(kind => kind.Shown)];
        return new Held(answer, others.Count switch { 0 => string.Empty, < 4 => $"except {string.Join(", ", others)}", _ => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"with {others.Count} exceptions") }, same[0].Decided.By);

        // What has to be named never gets a yes from a row that doesn't, which needs no saying; that it is refused does.
        IEnumerable<RuledType> OtherKinds() =>
        [
            .. (kinds.Count > 0 ? kinds : ruled).Where(kind => same.Exists(part => Decided(part.Tag, [kind]).Answer != answer)),
            .. kinds.Count > 0 || actions != AccessActions.Use || answer == AccessRule.Block ? [] : _privateKeys.Where(kind => same.Exists(part => Decided(part.Tag, [kind]).Answer == AccessRule.Block)),
        ];

        AccessDecision Decided(string? tag, IReadOnlyList<RuledType> held) => LinkedAccess.Strictest(
            from action in actions == AccessActions.Use ? [AccessActions.Commands, AccessActions.WebRequests] : new[] { actions }
            from kind in held
            select (place.Item is { } item
                ? access.Request(who, action, item, place.Field ?? "password", kind)!
                : (place.InSight ? Seeing(access) : access).RequestForNewItem(who, action, "password", kind, tag is null ? [] : [tag], place.Folder is { } folder ? [folder] : [])).Decide(now));
    }

    // The environments a place takes in, and what is in no project where it takes that in.
    private IEnumerable<(string Name, string? Tag)> PartsOf(AccessPlace place) => place switch
    {
        { Item: not null } => [(string.Empty, null)],
        { Project: { } project } => reader.Places.Where(known => known.ProjectId == project && (place.Stage is null || known.EnvironmentId == place.Stage)).Select(known => ($"{ShownName.Of(known.Project)} {ShownName.Of(known.Environment)}", known.Tags is [var tag, ..] ? tag : null)),
        { Names: not null } => [],
        { Stages: StageKind.Development } => [("development", AnyProject("dev"))],
        { Stages: StageKind.Production } => [("production", AnyProject("production"))],
        { Stages: StageKind.Any } => [("development", AnyProject("dev")), ("production", AnyProject("production"))],
        _ => [("what is in no project", null), ("development", AnyProject("dev")), ("production", AnyProject("production"))],
    };

    private static string AnyProject(string environment) => ProjectTag.TryFor(_noProject, environment, out var tag, out _) ? tag : throw new InvalidOperationException("the project's name is one");

    // For all agents a yes to use keys lets none be made, so making follows using only where the engine does.
    private bool MakingFollows(LinkedAccess access, AccessPlace place)
    {
        return PartsOf(place).All(part => Of(part.Tag, AccessActions.Commands) == Of(part.Tag, AccessActions.Make));

        AccessRule Of(string? tag, AccessActions action) => (place.InSight ? Seeing(access) : access).RequestForNewItem(who, action, "password", _secret, tag is null ? [] : [tag], []).Decide(now).Answer;
    }

    private sealed record Held(AccessRule Answer, string Except, string? By);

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
        .Where(sentence => Holds(sentence, action) && !IsGeneral(sentence, action))
        .Select(sentence => Row(sentence, action, Named(sentence)));

    // Making that a sentence allows or refuses along with using is what the row for using says.
    private static bool Holds(AccessSentence sentence, AccessActions action) =>
        (sentence.Actions & action) != 0 && (action != AccessActions.Make || (sentence.Actions & AccessActions.Use) == 0);

    // One of the rows there always is says it.
    private static bool IsGeneral(AccessSentence sentence, AccessActions action) => IsWide(sentence.Place) && (sentence.Kind is { } kind
        ? action == AccessActions.Use && sentence.Place.InSight && _privateKeys.Contains(kind)
        : sentence.Place switch
        {
            { InSight: true } or { Stages: StageKind.Any } => true,
            { Stages: not null } => action == AccessActions.Use,
            _ => sentence.Answer == AccessRule.Ask,
        });

    private AccessRow Row(AccessSentence sentence, AccessActions action, IReadOnlyList<Word> name)
    {
        IReadOnlyList<RuledType> kinds = sentence.Kind is { } kind ? [kind] : [];
        var held = HeldAt(reader.Current, action, sentence.Place, kinds, sentence.Answer);
        return new(name, action, sentence.Place, kinds, sentence.Who, held.Answer) { End = sentence.End, IsOwn = true, Except = held.Except };
    }

    private IReadOnlyList<Word> Named(AccessSentence sentence) => sentence switch
    {
        { Kind: { } kind, Place: { Stages: StageKind.Development or StageKind.Production } place } => [new Word($"{Capital(kind.Shown)}, {(place.Stages == StageKind.Production ? "production" : "development")}")],
        { Kind: { } kind, Place: var place } when IsWide(place) => [new Word(Capital(kind.Shown))],
        { Kind: { } kind } => [.. SettingWords.Place(sentence.Place, itemName), new Word($", {kind.Shown}")],
        { Place: { Stages: StageKind.Development } } => [new Word("Development")],
        { Place: { Stages: StageKind.Production } } => [new Word("Production")],
        { Place: { InSight: false } place } when IsWide(place) && place.Stages is null => [new Word("Everything")],
        _ => SettingWords.Place(sentence.Place, itemName),
    };

    private static string Capital(string words) => InvariantUpper.Of(words[..1]) + words[1..];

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
}
