namespace Keypaste.Core.Agents;

/// <summary>What a request can be about, as a page tries it: an environment, one added later, what is in no project, or a folder or item something is said of.</summary>
/// <param name="Name">What it is called.</param>
/// <param name="Project">Its project's name, or null where it stands for the projects nothing is said of, and for what is in none.</param>
/// <param name="Stage">Its kind of environment.</param>
/// <param name="Tag">The tag that puts an item there, or null.</param>
internal sealed record AccessSpot(string Name, string? Project, StageKind Stage, string? Tag)
{
    /// <summary>The folder, or null.</summary>
    internal string? Folder { get; init; }

    /// <summary>The item, or null for one not made yet.</summary>
    internal string? Item { get; init; }

    /// <summary>The field asked for.</summary>
    internal RequestSubject Field { get; init; } = RequestSubject.OfField("password");

    /// <summary>What that field stands for beside the others tried there, such as <c>passwords</c>, or nothing where one stands for all.</summary>
    internal string Part { get; init; } = string.Empty;

    /// <summary>Whether it stands for all of an item nothing is said of, rather than for a field something is.</summary>
    internal bool IsRest { get; init; }

    /// <summary>A field in no group that nothing is said of, or null where something is said of each.</summary>
    internal RequestSubject? Plain { get; init; } = RequestSubject.OfField("username");

    /// <summary>The kind of item to be made.</summary>
    internal ItemKind Kind { get; init; }

    /// <summary>The place, whatever is asked for there.</summary>
    internal AccessSpot Whole => this with { Field = RequestSubject.OfField("password"), Part = string.Empty, Kind = ItemKind.None };
}

/// <summary>One request a page tries, and the engine's answer to it.</summary>
/// <param name="Spot">What it is about.</param>
/// <param name="Action">What is asked for.</param>
/// <param name="Kind">The kind of value.</param>
/// <param name="Request">The request.</param>
/// <param name="Now">The answer.</param>
/// <param name="IfSeen">The answer were everything seen, which is what a row for everything it can see says.</param>
internal sealed record AccessProbe(AccessSpot Spot, AccessActions Action, RuledType Kind, AccessRequest Request, AccessDecision Now, AccessDecision IfSeen);

/// <summary>
/// The rows of an agent's page, read from the engine. A row is about an action in a place, for some kinds of value; its answer is what the
/// requests it names get, and whatever gets another answer without a more exact row saying so is named beside it.
/// </summary>
internal sealed class AccessRows
{
    /// <summary>A project no vault has, whose environments are judged by kind alone.</summary>
    private const string _noProject = "keypaste-any-project";

    /// <summary>An environment no project has, which says what one added later gets.</summary>
    private const string _noEnvironment = "keypaste-any-environment";

    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType[] _privateKeys = [new(FieldType.PrivateKey), new(FieldType.Passkey)];
    private static readonly RuledType[] _named = [.. RuledType.All.Where(kind => kind.NamedOnly)];
    private static readonly AccessActions[] _uses = [AccessActions.Commands, AccessActions.WebRequests];
    private static readonly RequestSubject[] _fields = [RequestSubject.OfField("password"), RequestSubject.OfField("username"), RequestSubject.OfField("url")];
    private static readonly RequestSubject _custom = RequestSubject.OfField("keypaste-any-field");

    private readonly LinkedAccess _access;
    private readonly LinkedAccess _seeing;
    private readonly Who _who;
    private readonly bool _isAlone;
    private readonly DateTimeOffset _now;
    private readonly Func<string, string?> _itemName;
    private readonly IReadOnlyList<RuledType> _kinds;
    private readonly RuledType? _rest;

    internal AccessRows(IAccessReader reader, LinkedAccess access, Who who, bool isAlone, DateTimeOffset now, Func<string, string?> itemName, IReadOnlyList<AccessSpot>? spots = null, AccessPlace? also = null)
    {
        (_access, _who, _isAlone, _now, _itemName) = (access, who, isAlone, now, itemName);
        _seeing = reader.Read(access.Sentences with { Seen = [new SightSentence(AccessStatement.NewId(), who, new AccessPlace { Vault = access.Vault }, Sight.Shown)] });
        Said = [.. access.Sentences.Access.Where(sentence => !sentence.IsDefault && !sentence.HasEnded && sentence.End?.HasPassed(now) != true && IsHere(sentence.Place) && sentence.Who.Includes(who))];
        Spots = spots ?? SpotsOf(reader.Places, [.. Said.Select(sentence => sentence.Place), .. also is null ? [] : new[] { also }]);

        // A kind nothing is said of stands for all of those.
        var ruled = Said.Select(sentence => sentence.Kind).OfType<RuledType>().Where(kind => !kind.NamedOnly).Distinct().ToList();
        _rest = RuledType.All.Where(kind => !kind.NamedOnly).OrderBy(kind => kind != _secret).Where(kind => !ruled.Contains(kind)).Cast<RuledType?>().FirstOrDefault();
        _kinds = [.. _rest is { } rest ? [rest] : (IEnumerable<RuledType>)[], .. ruled, .. _named];
    }

    /// <summary>Every action.</summary>
    internal static AccessActions Every { get; } = Enum.GetValues<AccessActions>().Aggregate((all, one) => all | one);

    /// <summary>The actions a page compares: all but making and replacing secrets, which no row shows and no agent can do.</summary>
    internal static AccessActions Shown { get; } = Every & ~(AccessActions.Make | AccessActions.Replace);

    /// <summary>What the page tries.</summary>
    internal IReadOnlyList<AccessSpot> Spots { get; }

    /// <summary>The sentences that hold for whose page it is, those for all agents included.</summary>
    internal IReadOnlyList<AccessSentence> Said { get; }

    /// <summary>Every request the page tries about some actions.</summary>
    /// <param name="actions">The actions.</param>
    /// <param name="like">The rows whose kinds are tried, to compare with; null for these.</param>
    internal IReadOnlyList<AccessProbe> Probes(AccessActions actions, AccessRows? like = null) =>
    [
        .. from action in SinglesOf(actions)
           from spot in Spots
           from kind in (like ?? this)._kinds
           let request = Request(_access, spot, action, kind)
           select new AccessProbe(spot, action, kind, request, request.Decide(_now), Request(_seeing, spot, action, kind).Decide(_now)),
    ];

    /// <summary>The rows about using keys: each place, kind or way with an answer of its own, then every environment by kind, everything else and what has to be named.</summary>
    internal IReadOnlyList<AccessRow> Using() => Read(AccessActions.Use,
    [
        .. Exact(AccessActions.Use, withWide: false),
        General("Development", AccessActions.Use, new AccessPlace { Vault = _access.Vault, Stages = StageKind.Development }),
        General("Production", AccessActions.Use, new AccessPlace { Vault = _access.Vault, Stages = StageKind.Production }),
        General("Everything else", AccessActions.Use, new AccessPlace { Vault = _access.Vault, Stages = StageKind.None }),
        General(SettingWords.PrivateKeys, AccessActions.Use, Seen, _privateKeys),
    ]);

    /// <summary>The rows about another action: the answer everywhere, what has to be named, then each place and kind with an answer of its own.</summary>
    internal IReadOnlyList<AccessRow> Doing(AccessActions action) => Read(action,
    [
        General(NameOf(action), action, Seen),
        .. action == AccessActions.Read ? [General("Private keys, passkeys and setup keys", action, Seen, _named)] : (IEnumerable<Scope>)[],
        .. Exact(action, withWide: false),
    ]);

    /// <summary>The rows for what is said of one agent alone.</summary>
    internal IReadOnlyList<AccessRow> Own(AccessActions action) => Read(action,
    [
        .. Exact(action, withWide: true).Select(scope => action == AccessActions.Use ? scope
            : scope with { Name = [new Word(NameOf(action)), .. scope is { Kinds.Count: 0, Place: { Stages: null } place } && IsWide(place) ? [] : InPlace(scope.Place, scope.Name)] }),
    ]);

    /// <summary>Whether a request is one a row names, and no more exact row does.</summary>
    /// <param name="row">The row.</param>
    /// <param name="rows">All of them.</param>
    /// <param name="probe">The request.</param>
    /// <param name="isNever">Whether the row says never, or is to, which covers what has to be named.</param>
    internal bool IsOf(AccessRow row, IReadOnlyList<AccessRow> rows, AccessProbe probe, bool isNever) =>
        Covers(row, probe, isNever) && !rows.Any(other => IsMoreExact(other, row, probe));

    /// <summary>Whether one answer gives more than another.</summary>
    internal static bool IsLooser(AccessRule one, AccessRule other) => one != other && LinkedAccess.Strictest([new AccessDecision(one, null), new AccessDecision(other, null)]).Answer == other;

    /// <summary>Private keys and passkeys.</summary>
    internal static IReadOnlyList<RuledType> PrivateKeys => _privateKeys;

    /// <summary>The kinds only a never covers without naming them.</summary>
    internal static IReadOnlyList<RuledType> NamedKinds => _named;

    /// <summary>The name of an action, as its row is headed.</summary>
    internal static string NameOf(AccessActions action) => action == AccessActions.Read ? "Read values into the conversation" : SettingWords.Action(action);

    /// <summary>Whether two places are one, whatever they were called.</summary>
    internal static bool IsSame(AccessPlace one, AccessPlace other) =>
        one.InSight == other.InSight && one.Project == other.Project && one.Stage == other.Stage && one.Stages == other.Stages
        && one.Folder == other.Folder && one.Item == other.Item && one.Fields == other.Fields && Equals(one.Field, other.Field) && one.Pattern == other.Pattern
        && (one.Project is not null || Equals(one.Names, other.Names));

    /// <summary>Whether a place is a whole vault or more, or every environment of a kind.</summary>
    internal static bool IsWide(AccessPlace place) => place is { Project: null, Names: null, Folder: null, Item: null, Fields: null, Pattern: null };

    private AccessPlace Seen => new() { Vault = _access.Vault, InSight = true };

    private bool IsHere(AccessPlace place) => place.Vault is null || string.Equals(place.Vault, _access.Vault, StringComparison.Ordinal);

    private bool IsMine(AccessSentence sentence) => sentence.Who == _who || (_isAlone && sentence.Who == Who.AllAgents);

    private static IEnumerable<AccessActions> SinglesOf(AccessActions actions) => Enum.GetValues<AccessActions>().Where(action => int.PopCount((int)action) == 1 && actions.HasFlag(action));

    private AccessRequest Request(LinkedAccess access, AccessSpot spot, AccessActions action, RuledType kind) => spot.Item is { } item
        ? access.Request(_who, action, item, spot.Field, kind)!
        : access.RequestFor(_who, action, new MappedItem(string.Empty, null, spot.Tag is { } tag ? [tag] : [], spot.Folder is { } folder ? [folder] : []) { Kind = spot.Kind }, spot.Field, kind);

    private IReadOnlyList<AccessSpot> SpotsOf(IReadOnlyList<AskedPlace> places, IReadOnlyList<AccessPlace> said)
    {
        // Projects nothing is said of all get the same, so two spots stand for them, however many the vault has.
        var isEachTried = said.Any(place => place.Project is null && place.Names is { } names && !places.Any(held => IsNamed(held, names)));
        var spots = Spotted([.. places.Where(held => isEachTried || said.Any(place => place.Project == held.ProjectId || (place.Names is { } names && IsNamed(held, names))))], said);
        return said.Any(place => place.Fields is not null) ? [.. spots.SelectMany(Parted)] : spots;

        static bool IsNamed(AskedPlace held, ProjectNames names) => string.Equals(held.Project, names.Project, StringComparison.OrdinalIgnoreCase);
    }

    // A group of fields has an answer of its own, so one field of each is tried in every place, the one in no group first.
    private IEnumerable<AccessSpot> Parted(AccessSpot spot)
    {
        var made = spot.Item is { } item ? _access.Request(_who, AccessActions.Commands, item, spot.Field, _secret)?.JudgedIn[0] : null;
        var isInProject = made is null ? spot.Tag is not null : made.In is not null;

        // A field something is said of has its own spot beside these.
        return spot is { Item: not null, IsRest: false } ? [spot] :
        [
            .. spot.Plain is { } plain ? [spot with { Field = plain, Part = "other fields" }] : (IEnumerable<AccessSpot>)[],
            .. spot.Field == _fields[0] ? [spot with { Part = Lower(FieldGroup.Passwords) }] : (IEnumerable<AccessSpot>)[],
            spot with { Field = _custom, Part = Lower(isInProject ? FieldGroup.ProjectKeys : made?.Item.Kind switch { ItemKind.Card => FieldGroup.CardFields, ItemKind.Identity => FieldGroup.IdentityFields, _ => FieldGroup.CustomFields }) },
            .. isInProject || made is not null ? (IEnumerable<AccessSpot>)[] :
            [
                spot with { Field = _custom, Kind = ItemKind.Card, Part = Lower(FieldGroup.CardFields) },
                spot with { Field = _custom, Kind = ItemKind.Identity, Part = Lower(FieldGroup.IdentityFields) },
            ],
        ];
    }

    private static string Lower(FieldGroup fields) => SettingWords.Fields(fields).ToLowerInvariant();

    private IReadOnlyList<AccessSpot> Spotted(IReadOnlyList<AskedPlace> places, IReadOnlyList<AccessPlace> said) =>
    [
        new("other projects", null, StageKind.Development, TagOf(_noProject, "dev")),
        new("other projects", null, StageKind.Production, TagOf(_noProject, "production")),
        new("what is in no project", null, StageKind.None, null),
        .. places.Where(place => place.Tags.Count > 0).Select(place => new AccessSpot(ShownName.Of(place.Environment), place.Project, _access.IsProduction(place.EnvironmentId) ? StageKind.Production : StageKind.Development, place.Tags[0])),
        .. places.Select(place => place.Project).Distinct(StringComparer.Ordinal).Where(project => ProjectTag.TryFor(project, _noEnvironment, out _, out _)).Select(project => new AccessSpot("environments added later", project, StageKind.Development, TagOf(project, _noEnvironment))),
        .. said.Where(place => place.Folder is not null).DistinctBy(place => place.Folder, StringComparer.Ordinal).Select(place => new AccessSpot(ShownName.Of(place.FolderName ?? "a folder"), null, StageKind.None, null) { Folder = place.Folder }),
        .. said.Where(place => place.Item is not null).GroupBy(place => place.Item!, StringComparer.Ordinal).SelectMany(OfItem),
    ];

    private IEnumerable<AccessSpot> OfItem(IGrouping<string, AccessPlace> said)
    {
        if (_access.Request(_who, AccessActions.Commands, said.Key, _fields[0], _secret) is null)
        {
            return [];
        }

        var fields = said.Select(place => place.Field).OfType<RequestSubject>().Distinct().ToList();
        return fields.Append(_fields.First(field => !fields.Contains(field)))
            .Select(field => new AccessSpot(Word.Join(NamedItem(said.Key, fields.Contains(field) ? field : null)), null, StageKind.Any, null) { Item = said.Key, Field = field, IsRest = !fields.Contains(field), Plain = _fields[1..].FirstOrDefault(each => !fields.Contains(each)) });
    }

    private static string TagOf(string project, string environment) => ProjectTag.TryFor(project, environment, out var tag, out _) ? tag : throw new ArgumentException("a project no tag can name", nameof(project));

    // What a row is about, before its answer is read.
    private sealed record Scope(IReadOnlyList<Word> Name, AccessActions Actions, AccessPlace Place, IReadOnlyList<RuledType> Kinds)
    {
        internal AccessSentence? By { get; init; }

        internal bool IsGeneral { get; init; }
    }

    private Scope General(string name, AccessActions actions, AccessPlace place, params RuledType[] kinds) => new([new Word(name)], actions, place, kinds)
    {
        IsGeneral = true,
        By = Holding(Said.Where(sentence => IsMine(sentence) && (sentence.Actions & actions) != 0 && IsSame(sentence.Place, place) && (sentence.Kind is { } kind ? kinds.Contains(kind) : kinds.Length == 0))),
    };

    // What is said of a place and a kind, one row for all that is: an agent's own holds over all agents', and one with an end over a lasting one.
    private static AccessSentence? Holding(IEnumerable<AccessSentence> said) =>
        said.OrderBy(sentence => sentence.Who.Kind == AskerKind.AllAgents).ThenBy(sentence => sentence.End is null).FirstOrDefault();

    private IEnumerable<Scope> Exact(AccessActions about, bool withWide)
    {
        List<List<AccessSentence>> groups = [];

        foreach (var sentence in Said.Where(sentence => IsMine(sentence) && Speaks(sentence, about)))
        {
            if (groups.Find(group => group[0].Kind == sentence.Kind && IsSame(group[0].Place, sentence.Place)) is { } same)
            {
                same.Add(sentence);
            }
            else
            {
                groups.Add([sentence]);
            }
        }

        foreach (var group in groups)
        {
            var parts = SinglesOf(about).Select(action => (Action: action, By: Holding(group.Where(sentence => sentence.Actions.HasFlag(action))))).Where(part => part.By is not null).ToList();
            var isWhole = parts.Count == SinglesOf(about).Count() && parts.TrueForAll(part => (part.By!.Answer, part.By.End, part.By.Who) == (parts[0].By!.Answer, parts[0].By!.End, parts[0].By!.Who));

            foreach (var (actions, by) in isWhole ? [(about, parts[0].By!)] : parts.Select(part => (part.Action, part.By!)))
            {
                if (withWide || !isWhole || !IsShownWide(by, about))
                {
                    var place = Named(by);
                    yield return new Scope(isWhole ? place : [new Word(actions == AccessActions.Commands ? "Run commands" : "Send web requests"), .. IsWide(by.Place) && by is { Kind: null, Place.Stages: null } ? [] : InPlace(by.Place, place)], actions, by.Place, by.Kind is { } kind ? [kind] : []) { By = by };
                }
            }
        }
    }

    private static IEnumerable<Word> InPlace(AccessPlace place, IReadOnlyList<Word> name) =>
        place.Fields is { } fields ? [new Word($" for {Lower(fields)}")] : [new Word(" in "), .. name];

    // Making that a sentence allows or refuses along with using is what the row for using says.
    private static bool Speaks(AccessSentence sentence, AccessActions about) =>
        (sentence.Actions & about) != 0 && (about != AccessActions.Make || (sentence.Actions & AccessActions.Use) == 0);

    // The rows there always are say it.
    private static bool IsShownWide(AccessSentence sentence, AccessActions about) => IsWide(sentence.Place) && (sentence, about) switch
    {
        ({ Kind: { } kind, Place.Stages: null }, AccessActions.Use) => _privateKeys.Contains(kind),
        ({ Kind: { } kind, Place.Stages: null }, AccessActions.Read) => kind.NamedOnly,
        ({ Kind: not null }, _) => false,
        (_, AccessActions.Use) => true,
        _ => sentence.Place.Stages is null,
    };

    private IReadOnlyList<AccessRow> Read(AccessActions about, IReadOnlyList<Scope> scopes)
    {
        var probes = Probes(about);
        List<AccessRow> rows = [.. scopes.Select(scope => new AccessRow(scope.Name, scope.Actions, scope.Place, scope.Kinds, scope.By?.Who ?? (_isAlone ? Who.AllAgents : _who), scope.By?.Answer ?? AccessRule.Ask)
        {
            End = scope.By?.End,
            IsOwn = scope.By is not null,
            IsGeneral = scope.IsGeneral,
            IsWide = scope.Place.Fields is not null || IsWide(scope.Place),
            Placed = [.. (scope.Kinds.Count == 0 ? [null] : scope.Kinds.Cast<RuledType?>()).SelectMany(kind => _access.Placed(_who, scope.Place, kind))],
        })];

        for (var index = 0; index < rows.Count; index++)
        {
            rows[index] = Answered(rows[index], rows, probes);
        }

        // One every more exact row has taken the place of decides nothing.
        return [.. rows.Where(row => row.IsGeneral || !probes.Any(probe => Covers(row, probe, isNever: false)) || probes.Any(probe => IsOf(row, rows, probe, row.Answer == AccessRule.Block))).Select(row => row with { Excepted = row.FollowsUse ? [] : ExceptedOf(row, rows, probes) })];
    }

    private AccessRow Answered(AccessRow row, List<AccessRow> rows, IReadOnlyList<AccessProbe> probes)
    {
        List<AccessProbe> its = [.. probes.Where(probe => IsOf(row, rows, probe, isNever: false))];

        if (its.Count == 0)
        {
            return row;
        }

        // A never for one place says it there, and so does any answer for a group of fields. Then what decides both ways of using a key stands for the row before what decides one.
        var open = its.FindAll(probe => !rows.Exists(other => other is { IsOwn: true, Kinds.Count: 0 } && (other.Answer == AccessRule.Block || other.Place.Fields is not null) && Rank(other.Place) > Rank(row.Place) && Covers(other, probe, other.Answer == AccessRule.Block)));
        // What nothing is said of stands for it before a project, an item or a kind something is.
        var plain = Narrowed(Narrowed(open, probe => probe.Kind == _rest), probe => probe.Spot is { Project: null, Item: null, Folder: null });
        var first = plain.Find(probe => ByOf(row, probe) is not { } by || by.Actions.HasFlag(row.Actions)) ?? plain.FirstOrDefault() ?? its[0];
        var answer = row.IsOwn && its.Exists(probe => AnswerOf(row, probe) == row.Answer) ? row.Answer
            : row.IsGeneral ? AnswerOf(row, first)
            : LinkedAccess.Strictest(its.Select(probe => DecidedOf(row, probe))).Answer;
        var by = ByOf(row, its.Find(probe => AnswerOf(row, probe) == answer)!);
        var isGiven = by is { IsDefault: false };
        return row with
        {
            Answer = answer,
            End = row.IsOwn && row.Answer == answer ? row.End : by?.End,
            For = row.IsOwn || !_isAlone || !isGiven ? row.For : by!.Who,
            IsGiven = isGiven,
            AsksOnce = row is { IsGeneral: true, Actions: AccessActions.Use, Place.Stages: StageKind.Development or StageKind.Production } && answer == AccessRule.Ask && !(isGiven && AsksEachTime(by!)),
            FollowsUse = row is { IsGeneral: true, Actions: AccessActions.Make } && its.TrueForAll(probe => (ByOf(row, probe) is not { IsDefault: false } said || (said.Actions & AccessActions.Use) != 0) && AnswerOf(row, probe) == UseOf(probe)),
        };

        static List<AccessProbe> Narrowed(List<AccessProbe> all, Predicate<AccessProbe> isPlain) => all.FindAll(isPlain) is { Count: > 0 } some ? some : all;

        AccessRule UseOf(AccessProbe probe) => LinkedAccess.Strictest(_uses.Select(use => Request(row.IsWide ? _seeing : _access, probe.Spot, use, probe.Kind).Decide(_now))).Answer;
    }

    /// <summary>Whether an Ask given asks each time: one for the whole vault or for all projects does, and one for what is seen asks once per project.</summary>
    internal static bool AsksEachTime(AccessSentence sentence) =>
        sentence.Place.Stages == StageKind.Any || (sentence is { Kind: null, Place: { InSight: false, Stages: null } } && IsWide(sentence.Place));

    private AccessSentence? ByOf(AccessRow row, AccessProbe probe) => DecidedOf(row, probe).By is { } id ? _access.Sentences.Access.FirstOrDefault(sentence => string.Equals(sentence.Id, id, StringComparison.Ordinal)) : null;

    private static AccessDecision DecidedOf(AccessRow row, AccessProbe probe) => row.IsWide ? probe.IfSeen : probe.Now;

    private static AccessRule AnswerOf(AccessRow row, AccessProbe probe) => DecidedOf(row, probe).Answer;

    private bool Covers(AccessRow row, AccessProbe probe, bool isNever) =>
        row.Actions.HasFlag(probe.Action)
        && (row.Kinds.Count > 0 ? row.Kinds.Contains(probe.Kind) : isNever || !probe.Kind.NamedOnly)
        && row.Placed.Any(placed => _access.IsAbout(placed, probe.Request));

    // A row nobody gave an answer says what holds where nothing else does, so it takes nothing from one that was given.
    internal bool IsMoreExact(AccessRow row, AccessRow other, AccessProbe probe) =>
        row.Key != other.Key && (row.IsOwn || !other.IsOwn) && Covers(row, probe, row.Answer == AccessRule.Block)
        && row.Placed.Any(one => _access.IsAbout(one, probe.Request) && other.Placed.Any(two => _access.IsAbout(two, probe.Request) && _access.IsInside(one, two, probe.Request)));

    private List<string> ExceptedOf(AccessRow row, List<AccessRow> rows, IReadOnlyList<AccessProbe> probes)
    {
        // Adding and changing has no row for what has to be named, so a yes says it leaves that out.
        var namesAll = row.Answer == AccessRule.Block || (row.Answer == AccessRule.Allow && row.Kinds.Count == 0 && (row.Actions & (AccessActions.Use | AccessActions.Read)) == 0);
        var isPrivateKeysAsking = row is { IsGeneral: true, Actions: AccessActions.Use, Kinds.Count: > 0, Answer: AccessRule.Ask };
        // A row for one way of using keys isn't answered by one for both, which says nothing of that way, and one that says all environments names each that differs.
        var isProject = row.Place is { Stage: null, Item: null, Folder: null } && (row.Place.Project ?? row.Place.Names?.Project) is not null;
        List<AccessRow> alike = [.. rows.Where(other => (other.Actions == row.Actions || !other.Actions.HasFlag(row.Actions)) && !(isProject && other.Place.Stage is not null))];
        List<AccessProbe> its = [.. probes.Where(probe => IsOf(row, alike, probe, namesAll) && !IsSaid(probe))];
        var others = its.Where(probe => AnswerOf(row, probe) != row.Answer).ToHashSet();
        List<string> names = [];

        Whole(its.GroupBy(probe => probe.Kind).ToList(), KindOf);
        Whole(its.GroupBy(probe => probe.Spot.Part, StringComparer.Ordinal).ToList(), part => part);
        Whole(its.GroupBy(probe => probe.Action).ToList(), WayOf);
        Whole(its.GroupBy(probe => (probe.Action, probe.Spot.Part)).ToList(), one => one.Part.Length > 0 ? $"{WayOf(one.Action)} for {one.Part}" : string.Empty);

        if (row.IsWide)
        {
            Whole(its.GroupBy(probe => probe.Spot.Stage).ToList(), stage => stage switch { StageKind.Development => "development", StageKind.Production => "production", StageKind.None => "what is in no project", _ => string.Empty }, isSplit: true);
            Whole([.. its.Where(probe => probe.Spot.Project is not null).GroupBy(probe => probe.Spot.Project, StringComparer.Ordinal)], project => ShownName.Of(project!), isSplit: true);
        }

        Whole(its.GroupBy(probe => probe.Spot.Whole).ToList(), NameOfSpot, isSplit: true);
        Whole(its.GroupBy(probe => probe.Spot).ToList(), spot => spot.Part.Length > 0 ? $"{spot.Part} in {NameOfSpot(spot)}" : NameOfSpot(spot), isSplit: true);
        names.AddRange(others.GroupBy(probe => (probe.Spot, probe.Kind)).Select(left => NameOfLeft(left.Key.Spot, left.Key.Kind, [.. left.Select(probe => probe.Action).Distinct()])));
        return [.. names.Distinct(StringComparer.Ordinal)];

        // Each group that gets another answer throughout is named once and left out of what follows.
        void Whole<T>(List<IGrouping<T, AccessProbe>> groups, Func<T, string> name, bool isSplit = false)
        {
            foreach (var group in groups.Where(group => (isSplit || groups.Count > 1) && name(group.Key).Length > 0 && group.All(probe => others.Contains(probe) || !its.Contains(probe)) && group.Any(others.Contains)))
            {
                names.Add(name(group.Key));
                others.ExceptWith(group);
                its.RemoveAll(group.Contains);
            }
        }

        // A kind nothing is said of was tried for all of those, so its own name would say too little.
        string KindOf(RuledType kind) => kind == _rest ? "other kinds of value" : kind.Shown;

        static string WayOf(AccessActions action) => action == AccessActions.Commands ? "commands" : "web requests";

        string NameOfLeft(AccessSpot spot, RuledType kind, AccessActions[] ways)
        {
            var what = (kind == _rest, spot.Part) switch { (true, var part) => part, (false, "") => KindOf(kind), (false, var part) => $"{KindOf(kind)} among {part}" };
            var way = ways.Length == 1 && ways[0] != row.Actions ? WayOf(ways[0]) : string.Empty;
            var named = way.Length > 0 && what.Length > 0 ? $"{way} for {what}" : way + what;
            return named.Length > 0 ? $"{named} in {NameOfSpot(spot)}" : NameOfSpot(spot);
        }

        string NameOfSpot(AccessSpot spot) => spot.Project is { } project && row.IsWide ? $"{ShownName.Of(project)} {spot.Name}" : spot.Name;

        bool IsNeverForSome(AccessRow other) => other.Answer == AccessRule.Block && other.Actions != row.Actions;

        // A row about something narrower says it already, and beside a row that asks so does a Never for one way of using keys. A Never for a group
        // of fields reaches into every place, where it can leave nothing to ask about, so each row it cuts into names it too. Private keys that ask
        // leave every Never to its own row, since naming those fields here would read as if private keys were passwords.
        bool IsSaid(AccessProbe probe) => alike.Exists(other => other.Key != row.Key
            && ((isPrivateKeysAsking && other.Answer == AccessRule.Block)
                || (other is not { Answer: AccessRule.Block, Place.Fields: not null }
                    && ((Rank(other.Place) > Rank(row.Place) && (row.Kinds.Count == 0 || other.Kinds.Count > 0)) || (row.Answer == AccessRule.Ask && IsNeverForSome(other)))))
            && other.Actions.HasFlag(probe.Action) && IsOf(other, rows, probe, other.Answer == AccessRule.Block) && other.Answer == AnswerOf(row, probe));
    }

    private static int Rank(AccessPlace place) => place switch
    {
        { Field: not null } => 6,
        { Item: not null } => 5,
        { Folder: not null } or { Stage: not null } => 4,
        { Project: not null } or { Names: not null } or { Pattern: not null } => 3,
        { Fields: not null } => 2,
        { Stages: not null } => 1,
        _ => 0,
    };

    private IReadOnlyList<Word> NamedItem(string item, RequestSubject? field)
    {
        var title = _itemName(item);
        return [.. SettingWords.Place(new AccessPlace { Item = item }, _itemName), .. SettingWords.InFolder(_access.FolderToTellApart(item)), .. field is null || string.Equals(field.Name, title, StringComparison.Ordinal) ? [] : (IEnumerable<Word>)[new Word(", "), new Word(ShownName.Of(field.Name), IsName: true)]];
    }

    private IReadOnlyList<Word> Named(AccessSentence sentence)
    {
        IReadOnlyList<Word> place = sentence.Place switch
        {
            { Item: { } item } => NamedItem(item, sentence.Place.Field),
            { Stages: StageKind.Development } => [new Word("Development")],
            { Stages: StageKind.Production } => [new Word("Production")],
            { Stages: StageKind.None } => [new Word("Everything else")],
            { InSight: false } wide when IsWide(wide) && wide.Stages is null => [new Word("Everything")],
            _ => SettingWords.Place(sentence.Place, _itemName),
        };
        return sentence.Kind is not { } kind ? place
            : IsWide(sentence.Place) && sentence.Place.Stages is null ? [new Word(Capital(kind.Shown))]
            : [.. place, new Word($", {kind.Shown}")];
    }

    private static string Capital(string words) => InvariantUpper.Of(words[..1]) + words[1..];
}
