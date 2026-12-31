using System.Runtime.CompilerServices;

namespace Keypaste.Access;

/// <summary>What a row of the tree is about.</summary>
public enum AccessNodeKind
{
    /// <summary>Everything the agent can find.</summary>
    Everything = 0,

    /// <summary>Every project it can find.</summary>
    Projects = 1,

    /// <summary>Production in every project.</summary>
    Production = 2,

    /// <summary>One project; under it, its environments.</summary>
    Project = 3,

    /// <summary>One environment; under it, each item something is said of.</summary>
    Environment = 4,

    /// <summary>One kind of item outside projects; under it, its folders, then its items in none.</summary>
    Outside = 5,

    /// <summary>What a folder has of the kind it is under; under it, its folders and items.</summary>
    Folder = 6,

    /// <summary>One item; under it, each field something is said of.</summary>
    Item = 7,

    /// <summary>One field or attachment.</summary>
    Field = 8,

    /// <summary>Using private keys and passkeys, which no wider row gives.</summary>
    PrivateKeys = 9,

    /// <summary>Reading values into the conversation, while that is on; under it, each place something is said of.</summary>
    ReadValues = 10,

    /// <summary>Adding and changing items; under it, each change.</summary>
    Changes = 11,

    /// <summary>One change, such as moving to Trash; under it, each place something is said of.</summary>
    Change = 12,

    /// <summary>A setting no other row is about, such as one for every password that an earlier keypaste kept.</summary>
    Other = 13,
}

/// <summary>Who gave the answer a row shows.</summary>
public enum AccessSource
{
    /// <summary>Nobody: keypaste asks where nothing is set.</summary>
    Default = 0,

    /// <summary>The person, for whom the page is about.</summary>
    Own = 1,

    /// <summary>The person, for all agents, on the page of one agent.</summary>
    AllAgents = 2,

    /// <summary>More than one of these, for different parts of the row.</summary>
    Several = 3,
}

/// <summary>What a change of a row is about.</summary>
/// <param name="Projects">How many projects.</param>
/// <param name="Items">How many of the vault's items, now.</param>
/// <param name="IsForLater">Whether what is added there later is covered too.</param>
/// <param name="Kinds">For Everything, each switch that is on, whose items it is for; a kind turned on afterwards asks.</param>
public sealed record AccessCover(int Projects, int Items, bool IsForLater, IReadOnlyList<ScopeKind> Kinds);

/// <summary>One row of what happens when an agent uses something.</summary>
/// <param name="Kind">What it is about.</param>
/// <param name="Name">Its name.</param>
/// <param name="Actions">What a change of it changes.</param>
/// <param name="Place">Where.</param>
/// <param name="Answers">Each answer a request there gets, the strictest last; more than one is mixed. Private keys and passkeys are told by their own row alone.</param>
/// <param name="Source">Who gave them.</param>
public sealed record AccessNode(AccessNodeKind Kind, IReadOnlyList<Word> Name, AccessActions Actions, AccessPlace Place, IReadOnlyList<AccessRule> Answers, AccessSource Source)
{
    /// <summary>The kinds of value it names, or nothing for a row about values that needn't be named.</summary>
    public IReadOnlyList<RuledType> Kinds { get; init; } = [];

    /// <summary>Which kind of item outside projects it is about or under, or null.</summary>
    public OutsideKind? Outside => Place.Outside;

    /// <summary>Its one answer, or null where it is mixed.</summary>
    public AccessRule? Answer => Answers is [var only] ? only : null;

    /// <summary>What is said of this very row, or null where nothing is and it goes by something wider.</summary>
    public AccessRule? Said { get; init; }

    /// <summary>When the row's own yes ends, or the end its parts share where it has none. Null for a lasting yes or no common end.</summary>
    public AccessEnd? End { get; init; }

    /// <summary>Whether parts of the row end differently, so even a lasting end would be misleading.</summary>
    public bool HasDifferentEnds { get; init; }

    /// <summary>The agent whose run it ends with, or null.</summary>
    public string? EndsWithRunOf { get; init; }

    /// <summary>Whether it opens to rows under it (<see cref="AgentAccessTree.Under"/>).</summary>
    public bool HasParts { get; init; }

    /// <summary>What tells it from the other rows, whatever its answers are.</summary>
    public string Key => $"{Kind}|{Place.Project} {Place.Stage} {Place.Stages} {Place.Outside} {Place.Folder} {Place.Item} {Place.Field?.Key} {Place.Fields} {Place.Pattern}|{Actions}|{string.Join(' ', Kinds.Select(kind => kind.Token))}";
}

/// <summary>A narrower setting a change leaves as it is.</summary>
/// <param name="Name">What it is about.</param>
/// <param name="Answer">What it says.</param>
/// <param name="IsOfAllAgents">Whether it is set for all agents, on the page of one agent.</param>
public sealed record AccessLeft(IReadOnlyList<Word> Name, AccessRule Answer, bool IsOfAllAgents);

/// <summary>What a change replaces besides the row's own answer. A Never is only ever changed on its own row.</summary>
[Flags]
public enum AccessReplacing
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>The narrower Asks, which the row's own answer then sets aside for as long as it holds. On the page of one agent that changes the answer for that agent alone, also where all agents' says to ask.</summary>
    Asks = 1,

    /// <summary>On the page of all agents, each agent's own answers except Never, set aside only where this answer holds.</summary>
    Agents = 2,
}

/// <summary>What another answer for a row comes to, worked out before it is kept.</summary>
/// <param name="Write">Makes the new sentences from those that hold when it is saved; it gives back the very sentences it was given where nothing can be written.</param>
/// <param name="Asks">The narrower settings that still ask.</param>
/// <param name="Nevers">The narrower settings that still refuse.</param>
/// <param name="Allows">The narrower settings that still give it without asking, as after a wide Never.</param>
/// <param name="Agents">On the page of all agents, the names of the agents whose own answer stays there.</param>
public sealed record AccessChange(Func<LinkedAccess, AccessSentences> Write, IReadOnlyList<AccessLeft> Asks, IReadOnlyList<AccessLeft> Nevers, IReadOnlyList<AccessLeft> Allows, IReadOnlyList<string> Agents);

/// <summary>
/// What happens when one agent, or any of them, uses something it can find, from everything down to one field. Every answer is the engine's own for
/// the requests a row is about, and a change gives back the sentences that make it so. A page of one agent changes that agent alone.
/// </summary>
/// <param name="reader">What decides.</param>
/// <param name="who">Whose page it is: one agent, or all agents.</param>
/// <param name="contents">What the vault holds.</param>
/// <param name="now">The time.</param>
public sealed class AgentAccessTree(IAccessReader reader, Who who, VaultContents contents, DateTimeOffset now)
{
    // A project no vault has, which says what one added later gets while there is none.
    private const string _noProject = "keypaste-any-project";

    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType[] _privateKeys = [new(FieldType.PrivateKey), new(FieldType.Passkey)];
    private static readonly RuledType[] _named = [.. RuledType.All.Where(kind => kind.NamedOnly)];
    private static readonly RequestSubject _password = RequestSubject.OfField("password");
    private static readonly RequestSubject _custom = RequestSubject.OfField("keypaste-any-field");
    private static readonly RequestSubject[] _standard = [_password, .. new[] { "username", "url", "notes", CredentialFields.Totp }.Select(RequestSubject.OfField)];

    // All choices of a menu use one snapshot. Computing a write does not mean the save succeeded.
    private sealed class Menu(LinkedAccess shown)
    {
        internal LinkedAccess Shown { get; } = shown;
        internal string? Written { get; set; }
    }

    private readonly ConditionalWeakTable<AccessNode, Menu> _menus = new();
    private Questions? _read;
    private ILookup<string, ContentFolder>? _folders;
    private ILookup<string, ContentItem>? _items;

    private ILookup<string, ContentFolder> Folders => _folders ??= contents.Folders.ToLookup(folder => folder.Id, StringComparer.OrdinalIgnoreCase);
    private ILookup<string, ContentItem> Items => _items ??= contents.Items.ToLookup(item => item.Id, StringComparer.OrdinalIgnoreCase);

    /// <summary>Every action.</summary>
    internal static AccessActions Every { get; } = Enum.GetValues<AccessActions>().Aggregate((all, one) => all | one);

    /// <summary>What adding and changing items is made of, in the order it is shown. Making and replacing secrets aren't here, since they always ask.</summary>
    public static IReadOnlyList<AccessActions> Changes { get; } = [AccessActions.Save, AccessActions.Edit, AccessActions.DeleteForever];

    /// <summary>Whose page it is.</summary>
    public Who Who => who;

    /// <summary>Whether a change can be written: until the person says which vault this is, nothing is.</summary>
    public bool CanChange => reader.Current.MayBe.Count == 0;

    /// <summary>How many values it may ask for in one request.</summary>
    public int MostTogether => reader.Current.Sentences.MostTogether(who);

    /// <summary>Whether how many values it may ask for in one request is set for it alone.</summary>
    public bool HasOwnTogether => reader.Current.Sentences.Together.Any(sentence => sentence.Who == who);

    /// <summary>How many things are set for this agent alone.</summary>
    public int OwnCount => Spoken(Every).Where(said => said.Who == who).DistinctBy(said => (RowOf(said), said.Actions)).Count() + (reader.Current.HasOwnScope(who) ? 1 : 0) + (reader.Current.HasOwnReading(who) ? 1 : 0) + (HasOwnTogether ? 1 : 0);

    /// <summary>
    /// The rows that always show: everything, all projects, production, each project, each kind the agent can find something of, private keys
    /// and passkeys, reading while it is on, changes, then each setting no other row is about.
    /// </summary>
    /// <returns>The rows.</returns>
    public IReadOnlyList<AccessNode> Top() =>
    [
        Node(AccessNodeKind.Everything, [new Word("Everything")], Here with { InSight = true }, All, hasParts: false),
        Node(AccessNodeKind.Projects, [new Word("All projects")], Here with { Stages = StageKind.Any }, All.Where(asked => asked.In is not null), hasParts: false),
        Node(AccessNodeKind.Production, [new Word("Production, all projects")], Here with { Stages = StageKind.Production }, All.Where(asked => asked.IsProduction), hasParts: false),
        .. AskedHere.Projects.OrderBy(same => same.First().In!.Project, StringComparer.CurrentCultureIgnoreCase)
            .Select(same => Node(AccessNodeKind.Project, [new Word(ShownName.Of(same.First().In!.Project, ShownName.WholeLength), IsName: true)], In(same.First().In!, isWhole: true), same, hasParts: true)),
        .. OutsideKinds.All.Where(kind => All.Any(asked => asked.Outside == kind && !asked.Kind.NamedOnly))
            .Select(kind => Node(AccessNodeKind.Outside, [new Word(kind == OutsideKind.PrivateKeys ? "SSH keys" : SettingWords.Outside(kind))], Here with { Outside = kind }, All.Where(asked => asked.Outside == kind), hasParts: All.Any(asked => asked.Outside == kind && asked.Item is not null) || SpokenFolders(kind).Any())),
        Naming(AccessNodeKind.PrivateKeys, SettingWords.PrivateKeys, AccessActions.Use, _privateKeys),
        .. reader.Current.Reads(who).IsOn ? [Doing(AccessNodeKind.ReadValues, AccessActions.Read)] : (IEnumerable<AccessNode>)[],
        Whole(),
        .. Others(),
    ];

    /// <summary>The rows under one, read only when it is opened.</summary>
    /// <param name="row">A row of this page.</param>
    /// <returns>Its rows, none for one without parts.</returns>
    public IReadOnlyList<AccessNode> Under(AccessNode row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row switch
        {
            { Kind: AccessNodeKind.Project, Place.Project: { } project } => [.. AskedHere.Projects[project].Where(asked => asked.In!.EnvironmentId.Length > 0)
                .GroupBy(asked => asked.In!.EnvironmentId, StringComparer.Ordinal)
                .OrderBy(same => same.First().In!.Environment, StringComparer.CurrentCultureIgnoreCase)
                .Select(same => Node(AccessNodeKind.Environment, [new Word(ShownName.Of(same.First().In!.Environment, ShownName.WholeLength), IsName: true)], In(same.First().In!, isWhole: false), same,
                    hasParts: same.Any(asked => asked.Item is { } item && IsSpokenOf(item.Id))))],
            { Kind: AccessNodeKind.Environment, Place.Stage: { } stage } => [.. AskedHere.Environments[stage].Select(asked => asked.Item).OfType<MappedItem>().DistinctBy(item => item.Id, StringComparer.Ordinal).Where(item => IsSpokenOf(item.Id)).Select(Item)],
            { Kind: AccessNodeKind.Outside, Outside: { } kind } => Held(kind, null),
            { Kind: AccessNodeKind.Folder, Outside: { } kind, Place.Folder: { } folder } => Held(kind, folder),
            { Kind: AccessNodeKind.Item, Place.Item: { } item } => [.. AskedHere.Said[item].Where(said => said.Place.Field is not null).DistinctBy(RowOf).Select(said => Said(said, AccessActions.Use))],
            { Kind: AccessNodeKind.PrivateKeys, Actions: AccessActions.Use } => [.. Spoken(AccessActions.Use).Where(said => said.Kind is { } kind && _privateKeys.Contains(kind) && said.Place.IsPartOfAVault).DistinctBy(RowOf).Select(said => Said(said, AccessActions.Use))],
            { Kind: AccessNodeKind.ReadValues } => [NamedReads(), .. Parts(AccessActions.Read)],
            { Kind: AccessNodeKind.Changes } => [.. Changes.Select(action => Doing(AccessNodeKind.Change, action))],
            { Kind: AccessNodeKind.Change } => Parts(row.Actions),
            _ => [],
        };
    }

    /// <summary>Reading the kinds that a wider yes cannot give.</summary>
    internal AccessNode NamedReads() => Naming(AccessNodeKind.PrivateKeys, "Private keys, passkeys and setup keys", AccessActions.Read, _named);

    // A project includes keys the agent cannot find. Compare the same requests for every agent, before filtering by scope.
    internal IEnumerable<(IReadOnlyList<AccessRule> Answers, bool IsItsOwn)> UsesIn(IReadOnlyList<AskedPlace> places)
    {
        var keys = InVault(Access).Where(asked => asked.In is not null && !asked.Kind.NamedOnly)
            .ToLookup(asked => (asked.In!.ProjectId, asked.In.EnvironmentId));
        foreach (var place in places)
        {
            var held = keys[(place.ProjectId, place.EnvironmentId)];
            if (place.EnvironmentId.Length == 0 || Access.Vault is null || !held.Any())
            {
                var request = Access.RequestForNewItem(who, AccessActions.Commands, RequestSubject.OfField("KEY"), _secret, place.Tags, Access.FoldersNamed(EnvConvention.GroupPath(place.Project)));
                yield return ([Answer(request)], false);
                continue;
            }

            var own = Access.SaidOf(who, In(place, isWhole: false), null).Any(said => (said.Actions & AccessActions.Use) != 0 && !said.HasEnded && said.End?.HasPassed(now) != true);
            yield return ([.. held.Select(asked => Answer(asked.Request(AccessActions.Commands)))], own);
        }

        AccessRule Answer(AccessRequest request) => request.Sees(now).Sight == Sight.Shown ? request.Decide(now).Answer : AccessRule.Block;
    }

    /// <summary>The row for a place, whether the tree shows it now or not.</summary>
    /// <param name="place">The place, a project or environment by its ID.</param>
    /// <returns>The row.</returns>
    public AccessNode At(AccessPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        return Said(new AccessSentence(string.Empty, who, AccessActions.Use, place, null, AccessRule.Ask), AccessActions.Use);
    }

    /// <summary>What a change of a row covers.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The counts.</returns>
    public AccessCover Covers(AccessNode row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var its = Of(row).ToList();
        var seen = SeenChoice.Of(reader.Current, who);
        var isWide = row.Place.IsWide;
        return new AccessCover(
            its.Select(asked => asked.In?.ProjectId).OfType<string>().Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).Count(),
            its.Select(asked => asked.Item?.Id).OfType<string>().Distinct(StringComparer.Ordinal).Count(),
            row.Place is { Item: null } && (!isWide || row.Place.Outside is not null || seen.AllProjects),
            !isWide || row.Place.Outside is not null || row.Place.Stages is not null ? [] : [.. seen.AllProjects || seen.Projects.Count > 0 ? [ScopeKind.Projects] : (IEnumerable<ScopeKind>)[], .. seen.Outside.Order().Select(OutsideKinds.SwitchOf)]);
    }

    /// <summary>What another answer for a row comes to.</summary>
    /// <param name="row">The row.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="end">When it ends, or null for when the person changes it.</param>
    /// <param name="replacing">What it replaces besides; the same change with this is the second press of a menu that named what stays.</param>
    /// <returns>The change and what it leaves.</returns>
    public AccessChange Change(AccessNode row, AccessRule answer, AccessEnd? end = null, AccessReplacing replacing = AccessReplacing.None)
    {
        ArgumentNullException.ThrowIfNull(row);

        var menu = Offered(row);
        var shown = menu.Shown;
        if (shown.MayBe.Count > 0 || (answer == AccessRule.Allow && row.Actions is AccessActions.Make or AccessActions.Replace))
        {
            return new AccessChange(access => access.Sentences, [], [], [], []);
        }

        // The preview and its action must use the same yes, including what is left of its scope.
        var keepsYes = answer == AccessRule.Allow && row.Said == answer;
        var changesEnd = keepsYes && (end != row.End || row.HasDifferentEnds);
        var proposed = keepsYes ? [] : KindsOf(row).Select(kind => shown.WithinScope(new AccessSentence(AccessStatement.NewId(), who, Meant(row.Actions, answer), row.Place, kind, answer) { End = end })).ToList();
        var after = PageOf(Apply(shown, []));
        var left = after.Deciding(row, answer).ToList();
        List<string> aside = [];

        if (answer != AccessRule.Ask && left.Exists(said => said.Answer == AccessRule.Ask) && (!changesEnd || replacing.HasFlag(AccessReplacing.Asks)))
        {
            // An item can hide its environment's Ask. Find every layer before the person chooses.
            var asks = Replacing(page => page.Deciding(row, answer).Where(said => said.Answer == AccessRule.Ask));
            var remaining = asks.After.Deciding(row, answer);
            // An Ask outside the remaining scope of a yes cannot be replaced by it.
            var settled = asks.Found.ExceptBy(remaining.Select(said => said.Id), said => said.Id, StringComparer.Ordinal);
            if (replacing.HasFlag(AccessReplacing.Asks))
            {
                aside.AddRange(settled.Select(said => said.Id));
                after = aside.Count == asks.Found.Count ? asks.After : PageOf(Apply(shown, aside));
                left = [.. after.Deciding(row, answer)];
            }
            else
            {
                left.RemoveAll(said => said.Answer == AccessRule.Ask);
                left.AddRange(settled);
            }
        }

        if (replacing.HasFlag(AccessReplacing.Agents) && who == Who.AllAgents)
        {
            var agents = Replacing(page => page.OwnAnswers(row, answer).Where(said => said.Answer != AccessRule.Block));
            aside.AddRange(agents.Found.Select(said => said.Id));
            after = agents.After;
        }

        return new AccessChange(Write, Named(AccessRule.Ask), Named(AccessRule.Block), Named(AccessRule.Allow), after.Differing(row, answer));

        AccessSentences Write(LinkedAccess access)
        {
            if (!CanWrite(access, row, shown) || (answer == AccessRule.Allow && !access.StillOn(shown, who, row.Place, row.Actions)))
            {
                return access.Sentences;
            }

            menu.Written = proposed is [var first, ..] ? first.Id : null;
            return Apply(access, aside).Sentences;
        }

        LinkedAccess Apply(LinkedAccess access, IReadOnlyList<string> ids) => keepsYes
            ? ChangedYes(access, row, end, ids)
            : Written(access, row, [.. proposed.Select(sentence => sentence with { SetsAside = ids })]);

        IReadOnlyList<AccessLeft> Named(AccessRule each) =>
            [.. left.Where(said => said.Answer == each).DistinctBy(said => (said.Who, RowOf(said))).Select(said => new AccessLeft(NameOf(said), each, said.Who != who))];

        (AgentAccessTree After, List<AccessSentence> Found) Replacing(Func<AgentAccessTree, IEnumerable<AccessSentence>> find)
        {
            var page = after;
            Dictionary<string, AccessSentence> found = new(StringComparer.Ordinal);
            while (true)
            {
                var before = found.Count;
                foreach (var sentence in find(page))
                {
                    found.TryAdd(sentence.Id, sentence);
                }

                if (found.Count == before)
                {
                    return (page, [.. found.Values]);
                }

                page = PageOf(Apply(shown, [.. aside, .. found.Keys]));
            }
        }
    }

    /// <summary>The sentences once nothing is said of a row, so it goes by something wider, on the page of one agent also by all agents'.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Clear(AccessNode row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var shown = Offered(row).Shown;
        return access => CanWrite(access, row, shown) ? Cleared(access, row, _ => true).Sentences : access.Sentences;
    }

    /// <summary>The sentences once it may ask for that many values in one request.</summary>
    /// <param name="most">How many.</param>
    /// <returns>The change.</returns>
    /// <exception cref="ArgumentOutOfRangeException">It is none, or more than a card shows.</exception>
    public Func<LinkedAccess, AccessSentences> AskTogether(int most)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(most, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(most, SetRequestRules.MaximumFields);
        return access => access.MayBe.Count > 0 ? access.Sentences
            : access.Sentences with { Together = [.. access.Sentences.Together.Where(sentence => sentence.Who != who), new TogetherSentence(AccessStatement.NewId(), who, most)] };
    }

    /// <summary>The sentences once how many values this agent may ask for in one request goes by all agents again.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowTogether() => access =>
        access.Sentences with { Together = [.. access.Sentences.Together.Where(sentence => sentence.Who != who)] };

    private LinkedAccess Access => reader.Current;

    private AccessPlace Here => new() { Vault = reader.Current.Vault };

    private IReadOnlyList<Asked> All => AskedHere.All;

    // Rows under a project, environment, folder or item can be opened in any order. Group their requests once per set of settings.
    private Questions AskedHere => _read is { } read && ReferenceEquals(read.Access, Access) ? read : _read = QuestionsOf(Access);

    private Questions QuestionsOf(LinkedAccess access) => new(access, () => Asking(access), [.. access.Sentences.Access.Where(said =>
        said is { IsDefault: false, HasEnded: false } && said.End?.HasPassed(now) != true && said.Who.Includes(who)
        && (said.Place.Vault is null || said.Place.Vault == access.Vault))]);

    private sealed class Questions(LinkedAccess access, Func<IEnumerable<Asked>> asking, IReadOnlyList<AccessSentence> spoken)
    {
        internal LinkedAccess Access { get; } = access;
        internal IReadOnlyList<AccessSentence> Spoken { get; } = spoken;
        internal IReadOnlyList<Asked> All => field ??= [.. asking()];
        internal ILookup<string, Asked> Projects => field ??= All.Where(asked => asked.In is { ProjectId.Length: > 0 }).ToLookup(asked => asked.In!.ProjectId, StringComparer.Ordinal);
        internal ILookup<string, Asked> Environments => field ??= All.Where(asked => asked.In is not null).ToLookup(asked => asked.In!.EnvironmentId, StringComparer.Ordinal);
        internal ILookup<string, Asked> Items => field ??= All.Where(asked => asked.Item is not null).ToLookup(asked => asked.Item!.Id, StringComparer.Ordinal);
        internal ILookup<string, AccessSentence> Said => field ??= Spoken.Where(said => (said.Actions & AccessActions.Use) != 0 && said.Place.Item is not null && said.Kind is null).ToLookup(said => said.Place.Item!, StringComparer.Ordinal);
        internal Dictionary<OutsideKind, ByFolder> Outside { get; } = [];
    }

    private sealed class ByFolder(IReadOnlyList<Asked> asked, IEnumerable<IReadOnlyList<string>> spoken)
    {
        internal ILookup<string?, MappedItem> Items { get; } = asked.Select(each => each.Item).OfType<MappedItem>().DistinctBy(item => item.Id, StringComparer.Ordinal).ToLookup(item => item.Folders is [var folder, ..] ? folder : null, StringComparer.Ordinal);
        internal ILookup<string, Asked> Under { get; } = asked.SelectMany(each => each.Folders.Select(folder => (folder, each))).ToLookup(pair => pair.folder, pair => pair.each, StringComparer.Ordinal);
        internal ILookup<string?, string> Inside => field ??= Items.SelectMany(group => group.Select(item => item.Folders)).Concat(spoken)
            .SelectMany(path => path.Select((id, index) => (Id: id, Parent: index + 1 < path.Count ? path[index + 1] : null))).Distinct()
            .ToLookup(pair => pair.Parent, pair => pair.Id, StringComparer.Ordinal);
    }

    /// <summary>Something the agent can find and use now: a value of an item, in one environment where it is in some.</summary>
    /// <param name="Item">The item, or null where a place has none yet and stands for what is added there.</param>
    /// <param name="In">The environment, or null outside projects.</param>
    /// <param name="Outside">The kind outside projects, or null in one.</param>
    /// <param name="Field">The field or attachment.</param>
    /// <param name="Kind">Its kind of value.</param>
    /// <param name="IsProduction">Whether the environment is production.</param>
    /// <param name="Request">The request for an action.</param>
    private sealed record Asked(MappedItem? Item, AskedPlace? In, OutsideKind? Outside, RequestSubject Field, RuledType Kind, bool IsProduction, Func<AccessActions, AccessRequest> Request)
    {
        private readonly Dictionary<AccessActions, AccessDecision> _decided = [];

        internal IReadOnlyList<string> Folders { get; init; } = Item?.Folders ?? [];

        // Using keys is shown by what commands get, the only way there is.
        internal IEnumerable<AccessDecision> Decide(AccessActions actions, DateTimeOffset now) => Enum.GetValues<AccessActions>()
            .Where(action => action is not (AccessActions.None or AccessActions.Use or AccessActions.WebRequests) && actions.HasFlag(action))
            .Select(action => _decided.TryGetValue(action, out var known) ? known : _decided[action] = Request(action).Decide(now));
    }

    private List<Asked> InVault(LinkedAccess access)
    {
        // Where no sentence names a kind of value or a group of fields, one field answers for the rest of its item.
        var isEachTried = access.Sentences.Access.Any(said => !said.IsDefault && (said.Place.Fields is not null || said.Kind is { NamedOnly: false }));
        var places = access.Places.ToLookup(place => place.Stage);
        var fields = access.Sentences.Access.Where(said => said.Place is { Item: not null, Field: not null }).ToLookup(said => said.Place.Item!, said => said.Place.Field!, StringComparer.Ordinal);
        List<Asked> found = [.. access.Items.SelectMany(item => OfItem(access, item, places, fields[item.Id], isEachTried))];
        var held = found.Where(asked => asked.In is not null).Select(asked => asked.In!.Stage).ToHashSet();
        found.AddRange(access.Places.Where(place => !held.Contains(place.Stage)).Select(place => New(access, place, place.Tags, ItemKind.None, _secret, _password)));
        return found;
    }

    private IEnumerable<Asked> Asking(LinkedAccess access)
    {
        var found = InVault(access);
        var kinds = found.Where(asked => !asked.Kind.NamedOnly).Select(asked => asked.Outside).OfType<OutsideKind>().ToHashSet();
        if (access.Places.Count == 0)
        {
            AddStage(new AskedPlace(_noProject, "dev", string.Empty, string.Empty));
            AddStage(new AskedPlace(_noProject, "production", string.Empty, string.Empty));
        }
        else if (AskedHere.Spoken.Any(said => said.Place.Stages == StageKind.Production))
        {
            // A chosen project can get its first production key later, without another project coming into scope.
            foreach (var project in access.Places.GroupBy(place => place.ProjectId, StringComparer.Ordinal).Where(group => !group.Any(place => IsProduction(access, place))))
            {
                AddStage(project.First() with { Environment = "production", EnvironmentId = string.Empty });
            }
        }

        // A setting on an empty folder still decides what will be added there.
        if (AskedHere.Spoken.Any(said => said.Place.Folder is not null))
        {
            var occupied = found.Where(asked => asked.Outside is not null && !asked.Kind.NamedOnly)
                .SelectMany(asked => asked.Folders.Select(folder => (asked.Outside, folder))).ToHashSet();
            foreach (var kind in OutsideKinds.All)
            {
                foreach (var path in SpokenFolders(kind, Every).Where(path => occupied.Add((kind, path[0]))))
                {
                    found.Add(New(access, null, [], OutsideKinds.TypesOf(kind).First(), _secret, _password, path));
                }
            }
        }

        found.AddRange(OutsideKinds.All.Where(kind => kind != OutsideKind.PrivateKeys && !kinds.Contains(kind)).SelectMany(OutsideKinds.TypesOf)
            .Select(type => New(access, null, [], type, _secret, _password)));

        return found.Where(asked => asked.Request(AccessActions.Commands).Sees(now).Sight == Sight.Shown);

        void AddStage(AskedPlace place) => found.Add(New(access, place, place.Tags, ItemKind.None, _secret, _password));
    }

    private Asked New(LinkedAccess access, AskedPlace? place, IReadOnlyList<string> tags, ItemKind type, RuledType kind, RequestSubject field, IReadOnlyList<string>? folders = null)
    {
        MappedItem item = new(string.Empty, null, tags, folders ?? []) { Kind = type };
        return new Asked(null, place, place is null ? OutsideKinds.IsPrivateKey(kind) ? OutsideKind.PrivateKeys : OutsideKinds.Of(type) : null,
            field, kind, place is not null && IsProduction(access, place), action => access.RequestFor(who, action, item, field, kind))
        {
            Folders = item.Folders,
        };
    }

    // Values of the kinds a row names that nothing holds now, as they would be asked for if something did.
    private IEnumerable<Asked> Imagined(AccessNode row)
    {
        var access = reader.Current;
        var placed = access.Placed(who, row.Place, row.Kinds.Count == 1 ? row.Kinds[0] : null);
        IReadOnlyList<RuledType> kinds = row.Kinds.Count > 0 ? row.Kinds : [_secret];
        IEnumerable<Asked> asked = row.Place.Item is { } item
            ? from held in access.Find(item)
              from kind in kinds
              from field in row.Place.Field is { } own ? [own] : new[] { _password, _custom }
              select new Asked(held, null, null, field, kind, IsProduction: false, action => access.Request(who, action, item, field, kind)!)
            : from kind in kinds
              from field in new[] { _password, _custom }
              from each in access.Places.DefaultIfEmpty(new AskedPlace(_noProject, "dev", string.Empty, string.Empty)).Select(place => New(access, place, place.Tags, ItemKind.None, kind, field)).Concat(Enum.GetValues<ItemKind>().Select(type => New(access, null, [], type, kind, field)))
              select each;
        return asked.Where(each => each.Request(AccessActions.Commands) is var request && request.Sees(now).Sight == Sight.Shown && placed.Any(place => access.IsAbout(place, request)));
    }

    private IEnumerable<Asked> OfItem(LinkedAccess access, MappedItem item, ILookup<KeyStage, AskedPlace> places, IEnumerable<RequestSubject> fields, bool isEachTried)
    {
        var spoken = fields.Concat(item.Fills.Keys).ToHashSet();
        var values = _standard.Concat(item.Subjects).Concat(spoken).Distinct().Select(field => (Field: field, Kind: item.KindOf(field))).ToList();
        var plain = values.Where(value => !value.Kind.NamedOnly).ToList();
        List<(RequestSubject Field, RuledType Kind)> tried =
        [
            .. isEachTried ? plain : plain.Where(value => spoken.Contains(value.Field)).Append(plain.First(value => !spoken.Contains(value.Field) || value.Field == plain[^1].Field)).Distinct(),
            .. values.Where(value => value.Kind.NamedOnly),
            .. values.Where(value => value.Kind.Type == FieldType.OneTimeCode && item.Subjects.Contains(value.Field)).Select(value => (value.Field, new RuledType(FieldType.OneTimeCode, SetupKey: true))),
        ];
        List<AskedPlace?> stages = [.. access.StagesOf(item.Id).SelectMany(stage => places[stage].DefaultIfEmpty(new AskedPlace(stage.Project, stage.Stage, string.Empty, string.Empty)))];
        return from place in stages.Count == 0 ? [null] : stages
               from value in tried
               select new Asked(item, place, place is not null ? null : item.OutsideOf(value.Kind), value.Field, value.Kind, place is not null && IsProduction(access, place),
                   action => access.Request(who, action, item.Id, value.Field, value.Kind, place?.Stage)!);
    }

    private static bool IsProduction(LinkedAccess access, AskedPlace place) => place.EnvironmentId.Length > 0 ? access.IsProduction(place.EnvironmentId) : EnvProfileNames.IsProtected(place.Environment);

    private AccessPlace In(AskedPlace at, bool isWhole) =>
        Here with { Project = at.ProjectId, Stage = isWhole ? null : at.EnvironmentId, Names = new ProjectNames(at.Project, isWhole ? null : at.Environment) };

    private AccessNode Node(AccessNodeKind kind, IReadOnlyList<Word> name, AccessPlace place, IEnumerable<Asked> its, bool hasParts, AccessActions actions = AccessActions.Use) =>
        Answered(new AccessNode(kind, name, actions, place, [], AccessSource.Default) { HasParts = hasParts }, its.Where(asked => !asked.Kind.NamedOnly));

    private AccessNode Naming(AccessNodeKind kind, string name, AccessActions actions, IReadOnlyList<RuledType> kinds) => Answered(
        new AccessNode(kind, [new Word(name)], actions, Here with { InSight = true }, [], AccessSource.Default) { Kinds = kinds, HasParts = actions == AccessActions.Use && Spoken(actions).Any(said => said.Kind is { } said2 && kinds.Contains(said2) && said.Place.IsPartOfAVault) },
        All.Where(asked => kinds.Contains(asked.Kind)));

    // One action besides using, everywhere; what has to be named is told by its own row.
    private AccessNode Doing(AccessNodeKind kind, AccessActions action) =>
        Node(kind, [new Word(SettingWords.Action(action))], Here with { InSight = true }, All, hasParts: action == AccessActions.Read || Spoken(action).Any(said => IsPart(said, action)), action);

    private static bool IsPart(AccessSentence said, AccessActions action) => said.Place.IsPartOfAVault || (said.Kind is { } kind && !(action == AccessActions.Read && kind.NamedOnly));

    private AccessNode Whole()
    {
        var parts = Changes.Select(action => Doing(AccessNodeKind.Change, action)).ToList();
        var sources = parts.Select(part => part.Source).Distinct().ToList();
        var said = parts.Select(part => part.Said).Distinct().ToList();
        var ends = parts.Where(part => part.Answers.Contains(AccessRule.Allow) || part.Said == AccessRule.Allow).Select(part => (part.End, part.EndsWithRunOf)).Distinct().ToList();
        var differ = ends.Count > 1 || parts.Exists(part => part.HasDifferentEnds);
        var shown = new AccessNode(AccessNodeKind.Changes, [new Word("Add and change items")], Changes.Aggregate((all, one) => all | one), Here with { InSight = true },
            [.. parts.SelectMany(part => part.Answers).Distinct().OrderBy(DecidedRule.Strictness)], sources is [var only] ? only : AccessSource.Several)
        {
            HasParts = true,
            Said = said is [var answer] ? answer : null,
            HasDifferentEnds = differ,
            End = !differ && ends is [var common] ? common.End : null,
            EndsWithRunOf = !differ && ends is [var run] ? run.EndsWithRunOf : null,
        };
        _menus.Add(shown, new Menu(reader.Current));
        return shown;
    }

    private IReadOnlyList<AccessNode> Parts(AccessActions action) => [.. Spoken(action).Where(said => IsPart(said, action)).DistinctBy(RowOf).Select(said => Said(said, action))];

    // Each setting that no row above is for, so whatever is set can be seen and changed, also about what the agent doesn't find now.
    private IEnumerable<AccessNode> Others() =>
    [
        .. Spoken(AccessActions.Use).Where(said => !HasRow(said)).DistinctBy(RowOf).Select(said => Said(said, AccessActions.Use)),
        .. reader.Current.Reads(who).IsOn ? [] : Spoken(AccessActions.Read).DistinctBy(RowOf).Select(said => Said(said, AccessActions.Read)),
        .. Spoken(AccessActions.Make).Where(said => (said.Actions & AccessActions.Use) == 0).DistinctBy(RowOf).Select(said => Said(said, AccessActions.Make)),
        .. Spoken(AccessActions.Replace).DistinctBy(RowOf).Select(said => Said(said, AccessActions.Replace)),
    ];

    private bool HasRow(AccessSentence said) => said switch
    {
        { Kind: { } kind } when _privateKeys.Contains(kind) => true,
        { Kind: not null } => false,
        { Place.Item: { } item } => AskedHere.Items[item].Any(asked => !asked.Kind.NamedOnly && (asked.In is { ProjectId.Length: > 0 } || asked.Outside is not null)),
        { Place: { Project: { } project, Stages: null } place } => AskedHere.Projects[project].Any(asked => place.Stage is null || asked.In!.EnvironmentId == place.Stage),
        { Place: { Outside: { } kind } place } => All.Any(asked => asked.Outside == kind && !asked.Kind.NamedOnly) && (place.Folder is null || Folders.Contains(place.Folder)),
        { Place: { Fields: not null } or { Pattern: not null } or { Folder: not null } or { Names: not null } } => false,
        { Place.Stages: StageKind.Development or StageKind.None } => false,
        _ => true,
    };

    private AccessNode Item(MappedItem item) => Node(AccessNodeKind.Item, NameOf(item.Id), Here with { Item = item.Id }, AskedHere.Items[item.Id],
        hasParts: AskedHere.Said[item.Id].Any(said => said.Place.Field is not null));

    // What a folder, or the top of the vault, holds of one kind: its folders with some in them, then its own items.
    private IReadOnlyList<AccessNode> Held(OutsideKind kind, string? folder)
    {
        var questions = AskedHere;
        if (!questions.Outside.TryGetValue(kind, out var byFolder))
        {
            byFolder = new ByFolder([.. questions.All.Where(asked => asked.Outside == kind && !asked.Kind.NamedOnly)], SpokenFolders(kind));
            questions.Outside.Add(kind, byFolder);
        }

        return
        [
            .. byFolder.Inside[folder].Select(held => (Id: held, Name: Folders[held].FirstOrDefault()?.Name)).OrderBy(held => held.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(held => Node(AccessNodeKind.Folder, [new Word(ShownName.Of(held.Name?[(held.Name.LastIndexOf('/', StringComparison.Ordinal) + 1)..] ?? "a folder", ShownName.WholeLength), IsName: true)], Here with { Outside = kind, Folder = held.Id, FolderName = held.Name },
                    byFolder.Under[held.Id], hasParts: true)),
            .. byFolder.Items[folder]
                .OrderBy(item => item.Name!.Title, StringComparer.CurrentCultureIgnoreCase).Select(Item),
        ];
    }

    // Each folder something is said of for a kind, after it those it is in, so its row shows while nothing is in it.
    private IEnumerable<IReadOnlyList<string>> SpokenFolders(OutsideKind kind, AccessActions actions = AccessActions.Use) => Spoken(actions).Where(said => said.Place.Outside == kind && said.Kind is null).Select(said => said.Place.Folder).OfType<string>()
        .SelectMany(folder => Folders[folder].Select(each => (IReadOnlyList<string>)[folder, .. each.Within.Select(within => within.ToLowerInvariant())]));

    private bool IsSpokenOf(string item) => AskedHere.Said.Contains(item);

    // What the person said of some actions, for whose page it is and for all agents.
    private IEnumerable<AccessSentence> Spoken(AccessActions actions) => AskedHere.Spoken.Where(said => (said.Actions & actions) != 0);

    private static (AccessPlace Place, RuledType? Kind) RowOf(AccessSentence said) => (said.Place with { Names = said.Place.Project is null ? said.Place.Names : null, FolderName = null, Vault = null, InSight = false }, said.Kind);

    private AccessNode Said(AccessSentence said, AccessActions actions)
    {
        var row = RowFor(said, actions);
        return Answered(row, Of(row));
    }

    private AccessNode RowFor(AccessSentence said, AccessActions actions)
    {
        var node = said.Place switch
        {
            { Field: not null } => AccessNodeKind.Field,
            { Item: not null } => AccessNodeKind.Item,
            { Folder: not null, Outside: not null } => AccessNodeKind.Folder,
            { Outside: not null } => AccessNodeKind.Outside,
            { Stage: not null } => AccessNodeKind.Environment,
            { Project: not null, Stages: null } => AccessNodeKind.Project,
            { Stages: StageKind.Production, Project: null } => AccessNodeKind.Production,
            { Stages: StageKind.Any, Folder: null } => AccessNodeKind.Projects,
            _ => AccessNodeKind.Other,
        };
        return new AccessNode(node, NameOf(said), actions, said.Place, [], AccessSource.Default)
        {
            Kinds = said.Kind is { } kind ? [kind] : [],
        };
    }

    /// <summary>What a row of this page is about now.</summary>
    private IEnumerable<Asked> Of(AccessNode row)
    {
        var placed = reader.Current.Placed(who, row.Place, row.Kinds.Count == 1 ? row.Kinds[0] : null);
        var candidates = row.Place.Item is { } item ? AskedHere.Items[item] : All;
        return candidates.Where(asked => (row.Kinds.Count > 0 ? row.Kinds.Contains(asked.Kind) : !asked.Kind.NamedOnly) && placed.Any(place => reader.Current.IsAbout(place, asked.Request(AccessActions.Commands))));
    }

    private List<(AccessRule Answer, AccessSentence? By)> Decisions(AccessNode row, IEnumerable<Asked> its)
    {
        var all = its.ToList();
        List<RuledType> unheld = [.. row.Kinds.Where(kind => !all.Exists(asked => asked.Kind == kind))];
        var requests = unheld.Count > 0 ? all.Concat(Imagined(row with { Kinds = unheld })) : all.Count > 0 ? all : Imagined(row);
        return [.. requests.SelectMany(asked => asked.Decide(row.Actions, now)).Distinct()
            .Select(decision => (decision.Answer, reader.Current.Sentence(decision.By) as AccessSentence))];
    }

    // A wider setting can still decide some requests when every child with its own setting ends sooner.
    internal IEnumerable<AccessNode> DecidingRows(AccessNode row)
    {
        foreach (var (answer, said) in Decisions(row, Of(row)))
        {
            if (said is { IsDefault: false } && answer != AccessRule.Block)
            {
                var part = RowFor(said, row.Actions);
                yield return part with
                {
                    Kind = row.Kind == AccessNodeKind.PrivateKeys ? row.Kind : part.Kind,
                    Answers = [answer],
                    Source = said.Who == who ? AccessSource.Own : AccessSource.AllAgents,
                    End = said.End,
                    EndsWithRunOf = said.EndsWithRunOf,
                };
            }
        }
    }

    private AccessNode Answered(AccessNode row, IEnumerable<Asked> its)
    {
        var decided = Decisions(row, its);
        var own = SaidOf(reader.Current, row, who).Where(sentence => !sentence.HasEnded && sentence.End?.HasPassed(now) != true)
            .OrderBy(sentence => sentence is { End: null, EndsWithRunOf: null }).ToList();
        var said = own.FirstOrDefault();

        if (decided.Count == 0)
        {
            decided = [(said?.Answer ?? AccessRule.Ask, said)];
        }

        var sources = decided.Select(each => each.By is not { IsDefault: false } by ? AccessSource.Default : by.Who == who ? AccessSource.Own : AccessSource.AllAgents).Distinct().ToList();
        var given = said is null ? decided.Where(each => each.Answer == AccessRule.Allow).Select(each => each.By).OfType<AccessSentence>()
            : own.Where(sentence => sentence.Answer == AccessRule.Allow);
        var ends = given.Select(sentence => (sentence.End, sentence.EndsWithRunOf)).Distinct().ToList();
        var shown = row with
        {
            Answers = [.. decided.Select(each => each.Answer).Distinct().OrderBy(DecidedRule.Strictness)],
            Source = sources is [var only] ? only : AccessSource.Several,
            Said = said?.Answer,
            HasDifferentEnds = ends.Count > 1,
            End = ends is [var common] ? common.End : null,
            EndsWithRunOf = ends is [var run] ? run.EndsWithRunOf : null,
        };
        _menus.Add(shown, new Menu(reader.Current));
        return shown;
    }

    private static IEnumerable<RuledType?> KindsOf(AccessNode row) => row.Kinds.Count == 0 ? [null] : row.Kinds.Cast<RuledType?>();

    private static IReadOnlyList<AccessSentence> SaidOf(LinkedAccess access, AccessNode row, Who by) =>
        [.. KindsOf(row).SelectMany(kind => access.SaidOf(by, row.Place, kind)).Where(sentence => (sentence.Actions & row.Actions) != 0)];

    private Menu Offered(AccessNode row)
    {
        var menu = _menus.GetValue(row, _ => new Menu(Access));
        if (menu.Written is { } id && Access.Sentence(id) is not null)
        {
            menu = new Menu(Access);
            _menus.AddOrUpdate(row, menu);
        }

        return menu;
    }

    private bool CanWrite(LinkedAccess access, AccessNode row, LinkedAccess shown) => access.MayBe.Count == 0 &&
        KindsOf(row).All(kind => access.IsUnchanged(shown, who, row.Place, kind, row.Actions));

    private AgentAccessTree PageOf(LinkedAccess access) => new(access, who, contents, now);

    private static LinkedAccess Read(LinkedAccess access, AccessSentences sentences) => ((IAccessReader)access).Read(sentences);

    private LinkedAccess Cleared(LinkedAccess access, AccessNode row, Func<AccessSentence, bool> isCleared) =>
        SaidOf(access, row, who).Where(isCleared).ToList() is { Count: > 0 } said ? Read(access, said.Aggregate(access.Sentences, (kept, one) => Without(kept, one, row.Actions))) : access;

    // Where one setting names both making a secret and using keys, making goes by using them.
    private static AccessSentences Without(AccessSentences sentences, AccessSentence one, AccessActions actions) => sentences with
    {
        Access =
        [
            .. sentences.Access.Select(sentence => sentence.Id == one.Id ? sentence with { Actions = sentence.Actions & ~((actions & AccessActions.Use) != 0 ? actions | AccessActions.Make : actions) } : sentence)
                .Where(sentence => sentence.Actions != AccessActions.None),
        ],
    };

    // A yes to use keys is for commands alone, the only way there is; what asks or refuses is meant for any way.
    private static AccessActions Meant(AccessActions actions, AccessRule answer) => answer == AccessRule.Allow ? actions & ~AccessActions.WebRequests : actions;

    private LinkedAccess Written(LinkedAccess access, AccessNode row, List<AccessSentence> said)
    {
        if (said.Count == 0)
        {
            return access;
        }

        // A lasting ask or never holds again once an answer with an end has ended.
        var kept = Cleared(access, row, sentence => said[0].End is null || sentence.End is not null || sentence.Answer == said[0].Answer);
        return said.Aggregate(kept, (held, one) => Read(held, held.With(one)));
    }

    private LinkedAccess ChangedYes(LinkedAccess access, AccessNode row, AccessEnd? end, IReadOnlyList<string> aside)
    {
        var given = SaidOf(access, row, who).Where(sentence => sentence is { Answer: AccessRule.Allow, HasEnded: false } && sentence.End?.HasPassed(now) != true);
        foreach (var sentence in given)
        {
            var actions = sentence.Actions & row.Actions;
            var changed = sentence with
            {
                Id = actions == sentence.Actions ? sentence.Id : AccessStatement.NewId(),
                Actions = actions,
                End = end,
                SetsAside = [.. sentence.SetsAside.Union(aside, StringComparer.Ordinal)],
            };
            var next = access.With(changed);
            access = Read(access, changed.Id == sentence.Id ? next : next.AlsoNaming(sentence.Id, changed.Id));
        }

        return access;
    }

    // Each sentence that gives something of a row another answer than one.
    private IReadOnlyList<AccessSentence> Deciding(AccessNode row, AccessRule answer) =>
        [.. Of(row).SelectMany(asked => asked.Decide(row.Actions, now)).Where(decision => decision.Answer != answer).Select(decision => reader.Current.Sentence(decision.By)).OfType<AccessSentence>().Where(said => !said.IsDefault).DistinctBy(said => said.Id, StringComparer.Ordinal)];

    private IEnumerable<AccessSentence> OwnAnswers(AccessNode row, AccessRule answer) =>
        Access.Askers.Where(each => each != who).SelectMany(each => new AgentAccessTree(Access, each, contents, now).Deciding(row, answer).Where(left => left.Who == each));

    // The agents that get another answer there by what is set for them alone.
    private IReadOnlyList<string> Differing(AccessNode row, AccessRule answer) => who != Who.AllAgents ? [] :
        [.. OwnAnswers(row, answer).Select(sentence => sentence.Who.Name!).Distinct(StringComparer.Ordinal)];

    private IReadOnlyList<Word> NameOf(string item) =>
        [.. SettingWords.Place(new AccessPlace { Item = item }, ItemName), .. SettingWords.InFolder(reader.Current.FolderToTellApart(item))];

    private IReadOnlyList<Word> NameOf(AccessSentence said)
    {
        IReadOnlyList<Word> place = said.Place switch
        {
            { Item: { } item, Field: { } field } => [.. NameOf(item), new Word(", "), new Word(ShownName.Of(field.Name), IsName: true)],
            { Item: { } item } => NameOf(item),
            { IsPartOfAVault: false } => [new Word("Everything")],
            _ => SettingWords.Place(said.Place, ItemName),
        };
        return said.Kind is not { } kind ? place : [.. place, new Word($", {kind.Shown}")];
    }

    private string? ItemName(string item) => Items[item].FirstOrDefault()?.Name.Title;
}
