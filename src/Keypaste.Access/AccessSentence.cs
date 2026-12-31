using System.Numerics;

namespace Keypaste.Access;

/// <summary>What an agent may do. Each is answered apart, and a sentence may name several.</summary>
[Flags]
public enum AccessActions
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Get the value itself, into its conversation.</summary>
    Read = 1,

    /// <summary>Run a command that has it, without seeing it.</summary>
    Commands = 2,

    /// <summary>Send a web request that carries it, without seeing it.</summary>
    WebRequests = 4,

    /// <summary>Use it without seeing it, either way.</summary>
    Use = Commands | WebRequests,

    /// <summary>Have keypaste make a new secret. Where no sentence says so, the answer for using that stage's keys.</summary>
    Make = 8,

    /// <summary>Save a key the agent was given.</summary>
    Save = 16,

    /// <summary>Edit, move or send to Trash.</summary>
    Edit = 32,

    /// <summary>Put another value in place of one that is there.</summary>
    Replace = 64,

    /// <summary>Delete with no way back.</summary>
    DeleteForever = 128,
}

/// <summary>How much an agent knows of a place. It is what the person shows, never a question about one request.</summary>
public enum Sight
{
    /// <summary>It isn't told the item is there; it can describe a need, and the person picks.</summary>
    Unlisted = 0,

    /// <summary>It sees the name.</summary>
    Shown = 1,

    /// <summary>The item is not even suggested to the person, and every action on it is refused.</summary>
    Never = 2,
}

/// <summary>Which askers a <see cref="Who"/> means.</summary>
public enum AskerKind
{
    /// <summary>Every agent, one without a name included. A terminal isn't an agent.</summary>
    AllAgents = 0,

    /// <summary>One agent, by its name.</summary>
    Agent = 1,

    /// <summary>Terminals, which can't say what is asking in them.</summary>
    Terminals = 2,
}

/// <summary>Who a sentence is for, or who asks.</summary>
public sealed record Who
{
    private Who(AskerKind kind, string? name) => (Kind, Name) = (kind, name);

    /// <summary>All agents.</summary>
    public static Who AllAgents { get; } = new(AskerKind.AllAgents, null);

    /// <summary>Terminals.</summary>
    public static Who Terminals { get; } = new(AskerKind.Terminals, null);

    /// <summary>Which.</summary>
    public AskerKind Kind { get; }

    /// <summary>The agent's name, for one agent.</summary>
    public string? Name { get; }

    /// <summary>One agent.</summary>
    /// <param name="name">Its name.</param>
    /// <returns>The agent.</returns>
    /// <exception cref="ArgumentException">It isn't a name one agent can have.</exception>
    public static Who Agent(string name) =>
        AgentNames.IsNamed(name) ? new Who(AskerKind.Agent, name) : throw new ArgumentException("an agent's settings need its name", nameof(name));

    /// <summary>The agent asking through a bridge; one without a name of its own goes by the sentences for all agents.</summary>
    /// <param name="label">The bridge's raw label, or null.</param>
    /// <returns>The agent, or all agents.</returns>
    public static Who Asking(string? label) => AgentNames.IsNamed(label) ? new Who(AskerKind.Agent, label) : AllAgents;

    /// <summary>Whether a sentence for this one is about an asker.</summary>
    internal bool Includes(Who asker) => this == asker || (Kind == AskerKind.AllAgents && asker.Kind == AskerKind.Agent);
}

/// <summary>When a sentence stops holding, if it does.</summary>
public sealed record AccessEnd
{
    private AccessEnd(DateTimeOffset? time) => Time = time;

    /// <summary>When keypaste locks.</summary>
    public static AccessEnd AtLock { get; } = new((DateTimeOffset?)null);

    /// <summary>The time, or null for when keypaste locks.</summary>
    public DateTimeOffset? Time { get; }

    /// <summary>At a time.</summary>
    /// <param name="time">The first moment it no longer holds.</param>
    /// <returns>The end.</returns>
    public static AccessEnd At(DateTimeOffset time) => new(time);

    /// <summary>Whether a time has come; a lock is told apart, since no clock says it.</summary>
    internal bool HasPassed(DateTimeOffset now) => Time <= now;
}

/// <summary>Stages by kind, in every project.</summary>
public enum StageKind
{
    /// <summary>Every stage of every project.</summary>
    Any = 0,

    /// <summary>Those that are not production.</summary>
    Development = 1,

    /// <summary>Those kept as production (<see cref="AccessSentences.Stages"/>), and one without an ID by its name (<see cref="EnvProfileNames.IsProtected"/>).</summary>
    Production = 2,

    /// <summary>No stage: what is in no project. A yes for it reaches only what the asker can see.</summary>
    None = 3,
}

/// <summary>Fields by where they are rather than by their type, as keypaste 1.0.2 grouped them for its rules; a field can be in two.</summary>
public enum FieldGroup
{
    /// <summary>Each item's password.</summary>
    Passwords = 0,

    /// <summary>A project's keys: the custom fields of an item in one.</summary>
    ProjectKeys = 1,

    /// <summary>The custom fields of a card in no project.</summary>
    CardFields = 2,

    /// <summary>The custom fields of an identity in no project.</summary>
    IdentityFields = 3,

    /// <summary>The custom fields of every item in no project, a card's and an identity's among them.</summary>
    CustomFields = 4,
}

/// <summary>What a project and stage were called when last seen, for a person to read; <see cref="AccessPlace.Project"/> says which they are.</summary>
/// <param name="Project">The project's name.</param>
/// <param name="Stage">The stage's name, or null for the whole project.</param>
public sealed record ProjectNames(string Project, string? Stage)
{
    /// <summary>For a sentence carried over by name, whether it was written for this vault alone, so finding no such project is a question and not merely another vault's name.</summary>
    public bool IsExpected { get; init; }
}

/// <summary>
/// Where a sentence applies. Each part that is set narrows it, and one with none set is everywhere. A project, stage, folder and item go
/// by their IDs, which a rename, a move and another of the same name leave alone, in the vault the sentence was written for.
/// </summary>
public sealed record AccessPlace
{
    private readonly string? _item;
    private readonly string? _folder;

    /// <summary>Everywhere.</summary>
    public static AccessPlace Everywhere { get; } = new();

    /// <summary>One vault, by the ID it was given when first read (<see cref="LinkedAccess.Vault"/>).</summary>
    public string? Vault { get; init; }

    /// <summary>
    /// Everything the asker can see, in <see cref="Vault"/> or in every vault, so it grows with that. It lies just inside the vault or
    /// everywhere, and every narrower place lies inside it. No other part goes with it.
    /// </summary>
    public bool InSight { get; init; }

    /// <summary>One project, by any ID it has.</summary>
    public string? Project { get; init; }

    /// <summary>One stage of <see cref="Project"/>, by any ID it has.</summary>
    public string? Stage { get; init; }

    /// <summary>What they were called when last seen. Alone, with no <see cref="Project"/>, the name a carried-over sentence is still to be matched by.</summary>
    public ProjectNames? Names { get; init; }

    /// <summary>Stages of one kind, or what is in none.</summary>
    public StageKind? Stages { get; init; }

    /// <summary>One kind of item outside projects, alone or in one <see cref="Folder"/>.</summary>
    public OutsideKind? Outside { get; init; }

    /// <summary>One folder and those inside it, by the group's UUID as hex.</summary>
    public string? Folder
    {
        get => _folder;
        init => _folder = value?.ToLowerInvariant();
    }

    /// <summary>The folder's path when last read, for a person to read: once it is gone, <see cref="Folder"/> says nothing to them.</summary>
    public string? FolderName { get; init; }

    /// <summary>One item, by its UUID as hex.</summary>
    public string? Item
    {
        get => _item;
        init => _item = value?.ToLowerInvariant();
    }

    /// <summary>One field of <see cref="Item"/>.</summary>
    public RequestSubject? Field { get; init; }

    /// <summary>One group of fields of every item, in <see cref="Vault"/> or in every vault. No narrower part goes with it.</summary>
    public FieldGroup? Fields { get; init; }

    /// <summary>What one <c>--expose</c> pattern reaches, kept as the pattern since it also covers items added later. A project is named by <see cref="Project"/>, never by the pattern.</summary>
    public string? Pattern { get; init; }

    /// <summary>Whether it has a part narrower than a vault.</summary>
    internal bool IsPartOfAVault => Project is not null || Names is not null || Stages is not null || Outside is not null || Folder is not null || Item is not null || Fields is not null || Pattern is not null;

    /// <summary>Whether it is as wide as everything, all projects, production everywhere or one kind outside them, so a yes for it covers only what could be found when it was given (<see cref="ScopeKept"/>).</summary>
    internal bool IsWide => Project is null && Names is null && Folder is null && Item is null && Pattern is null;

    /// <summary>Whether the parts fit together: a stage a project's, a field an item's, what is in sight or in a folder going by that alone, and whatever has an ID in one vault.</summary>
    internal bool IsWhole =>
        (Stage is null || Project is not null) && (Field is null || Item is not null)
        && (Fields is null || !(this with { Fields = null }).IsPartOfAVault)
        && (Outside is null || !(this with { Outside = null, Folder = null, FolderName = null }).IsPartOfAVault)
        && !(InSight && IsPartOfAVault) && (Folder is null || (Project is null && Names is null))
        && (Vault is not null || (Project is null && Names is null && Folder is null && Item is null))
        && (Pattern is null || !EntryExposure.TryReadProject(Pattern, out _, out _, out _));
}

/// <summary>What an agent could find when a wide yes was given, which is all the yes covers: a kind turned on, a project ticked or a type of item made up afterwards asks.</summary>
/// <param name="Places">Every project or those chosen, and the folders and items picked.</param>
/// <param name="Kinds">Each type of item outside projects.</param>
/// <param name="HasPrivateKeys">Whether private keys and passkeys outside projects.</param>
public sealed record ScopeKept(IReadOnlyList<AccessPlace> Places, IReadOnlyList<ItemKind> Kinds, bool HasPrivateKeys)
{
    /// <summary>Whether both keep the same places and kinds, so a file need only name them once.</summary>
    /// <param name="other">The other choice.</param>
    /// <returns>Whether they are alike.</returns>
    public bool Equals(ScopeKept? other) => ReferenceEquals(this, other) || (other is not null && HasPrivateKeys == other.HasPrivateKeys && Kinds.SequenceEqual(other.Kinds) && Places.SequenceEqual(other.Places));

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = new();
        hash.Add(HasPrivateKeys);
        foreach (var kind in Kinds)
        {
            hash.Add(kind);
        }

        foreach (var place in Places)
        {
            hash.Add(place);
        }

        return hash.ToHashCode();
    }

    /// <summary>Whether nothing is left of it, so a yes with it covers nothing.</summary>
    internal bool IsEmpty => Places.Count == 0 && Kinds.Count == 0 && !HasPrivateKeys;
}

/// <summary>What every sentence has: who it is for, where, and an ID that stays its own.</summary>
/// <param name="Id">Its ID, which a decision names it by.</param>
/// <param name="Who">Who it is for.</param>
/// <param name="Place">Where.</param>
public abstract record AccessStatement(string Id, Who Who, AccessPlace Place)
{
    /// <summary>What a wide yes covers, or the places shown together by one choice of projects. An agent's wide yes without it covers nothing.</summary>
    public ScopeKept? Kept { get; init; }

    /// <summary>Whether keypaste supplied it, so anything the person wrote beats it.</summary>
    public bool IsDefault { get; init; }

    /// <summary>When it stops holding, or null for no end.</summary>
    public AccessEnd? End { get; init; }

    /// <summary>For an ask or never on a field, the item's other custom fields and attachments when the person said it; any it doesn't list asks.</summary>
    public IReadOnlyList<RequestSubject> OtherFields { get; init; } = [];

    /// <summary>Whether a yes was read in its vault once the project or stage it was given for was deleted, so it holds no more even where that is undone.</summary>
    public bool HasEnded { get; init; }

    /// <summary>The stable ID of one part of this setting.</summary>
    internal string PartId(string part) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{Id}\n{part}")))[..16];

    /// <summary>A new random ID.</summary>
    /// <returns>Sixteen lower-case hex characters.</returns>
    public static string NewId() => RandomNumberGenerator.GetHexString(16, lowercase: true);
}

/// <summary>One sentence about access: who may do what, where, with which kind of value, and whether they are asked.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Who">Who it is for.</param>
/// <param name="Actions">What it is about.</param>
/// <param name="Place">Where.</param>
/// <param name="Kind">The kind of value, or null for every kind; a yes reaches a <see cref="RuledType.NamedOnly"/> kind only by naming it.</param>
/// <param name="Answer"><see cref="AccessRule.Allow"/> is without asking, and <see cref="AccessRule.Block"/> is never.</param>
public sealed record AccessSentence(string Id, Who Who, AccessActions Actions, AccessPlace Place, RuledType? Kind, AccessRule Answer)
    : AccessStatement(Id, Who, Place)
{
    /// <summary>The actions that ask beside this yes. Each part keeps its own ID when either is changed.</summary>
    internal AccessSentence AskingFor(AccessActions actions) => this with
    {
        Id = PartId("ask"),
        Actions = actions,
        Answer = AccessRule.Ask,
        Picks = [],
        Kept = null,
        SetsAside = [],
        EndsWithRunOf = null,
    };

    /// <summary>The same refusal for one agent, with an ID of its own so either answer can change independently.</summary>
    internal AccessSentence HeldFor(Who who, AccessActions actions) => this with { Id = PartId(who.Name!), Who = who, Actions = actions };

    /// <summary>For a yes given while picking one of several items that share a name, each name and its items (<see cref="PickOf"/>) it goes on settling.</summary>
    public IReadOnlyList<string> Picks { get; init; } = [];

    /// <summary>
    /// The IDs of the asks and agents' own yeses this answer sets aside wherever it holds. An ask or never said later has an
    /// ID of its own and holds, and these hold again once this answer ends, is changed or no longer covers the place.
    /// </summary>
    public IReadOnlyList<string> SetsAside { get; init; } = [];

    /// <summary>
    /// For a yes to all agents, the agent whose run it ends with, as the person was told when they gave it, whoever is connected by then; null
    /// for one that outlasts it. The file says so, and only the open session knows the run.
    /// </summary>
    public string? EndsWithRunOf { get; init; }

    /// <summary>A name as an agent asked for it with every item answering to it and the one picked, so a pick ends when one is added, renamed or removed, and settles one item however much the yes covers.</summary>
    /// <param name="name">The name as the request gave it.</param>
    /// <param name="items">The UUIDs of the items answering to it, as hex.</param>
    /// <param name="picked">What tells the item picked from the others: its UUID, and the field where one item answers with several.</param>
    /// <returns>A short hash, so the file names none of them.</returns>
    public static string PickOf(string name, IEnumerable<string> items, string picked)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(picked);

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{string.Join(',', items.Select(item => item.ToLowerInvariant()).Order(StringComparer.Ordinal))}\n{picked.ToLowerInvariant()}\n{name}")))[..32];
    }
}

/// <summary>One sentence about what an agent can see.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Who">Who it is for.</param>
/// <param name="Place">Where.</param>
/// <param name="Sight">How much it knows there.</param>
public sealed record SightSentence(string Id, Who Who, AccessPlace Place, Sight Sight) : AccessStatement(Id, Who, Place)
{
    /// <summary>The places this setting shows, including the parts of a project selection.</summary>
    internal IEnumerable<AccessPlace> Shown => Sight != Sight.Shown ? [] : Kept?.Places ?? [Place];

    /// <summary>The projects chosen together, each one, folder, item or pattern still deciding by its own place.</summary>
    internal static SightSentence Choosing(string id, Who who, string? vault, IReadOnlyList<AccessPlace> places) =>
        new(id, who, new AccessPlace { Vault = vault, Stages = StageKind.Any }, Sight.Shown) { Kept = new ScopeKept(places, [], HasPrivateKeys: false) };

    /// <summary>Which projects still get each shared yes by ID, kept with the agent's own scope until it follows all agents again.</summary>
    internal IReadOnlyDictionary<string, IReadOnlySet<string>> ProjectsOf { get; init; } = System.Collections.ObjectModel.ReadOnlyDictionary<string, IReadOnlySet<string>>.Empty;
}

/// <summary>Whether one agent, or all of them, may have a value put into the conversation at all.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Who">Who it is for.</param>
/// <param name="IsOn">Whether they may ask for one.</param>
public sealed record ReadingSentence(string Id, Who Who, bool IsOn)
{
    /// <summary>The IDs of all agents' yeses to reading a value that were there when it was turned on for this agent again; none of them is for it, so what was turned off asks.</summary>
    public IReadOnlyList<string> SetsAside { get; init; } = [];
}

/// <summary>How many values one agent, or all of them, may ask for in one request.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Who">Who it is for.</param>
/// <param name="Most">How many, from one to <see cref="SetRequestRules.MaximumFields"/>.</param>
public sealed record TogetherSentence(string Id, Who Who, int Most);

/// <summary>One stage of a project a key is used in.</summary>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage.</param>
public sealed record KeyStage(string Project, string Stage);

/// <summary>An item in one of the stages it is judged by.</summary>
/// <param name="Item">The item, with an empty ID for one not made yet.</param>
/// <param name="In">The stage, or null for a key in no project.</param>
/// <param name="Doubted">Each stage it left or may be in, where an ask or never still holds.</param>
internal sealed record JudgedItem(MappedItem Item, ItemPlace? In, IReadOnlyList<ItemPlace> Doubted);

/// <summary>
/// One request: one action on one field of one item, or on one an item is to be made for. Only <see cref="LinkedAccess"/> makes one, and
/// what made it decides it, so sentences and places read at different moments never meet.
/// </summary>
public sealed class AccessRequest
{
    private readonly LinkedAccess _access;

    internal AccessRequest(LinkedAccess access, Who who, AccessActions action, IReadOnlyList<JudgedItem> judgedIn, RequestSubject field, RuledType kind)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(field);

        if (!BitOperations.IsPow2((int)action))
        {
            throw new ArgumentException("a request is about one action", nameof(action));
        }

        (_access, Who, Action, JudgedIn, Field, Kind) = (access, who, action, judgedIn, field, kind);
    }

    internal Who Who { get; }

    internal AccessActions Action { get; }

    internal RequestSubject Field { get; }

    internal RuledType Kind { get; }

    /// <summary>Whether the person marked the value "not secret", which answers what would be asked about reading it.</summary>
    internal bool IsNotSecret { get; init; }

    /// <summary>
    /// What it is judged as: the item, with an empty ID for one not made yet, in the stage asked for, or in every stage it is in when none
    /// was named or it isn't in the one that was, so neither gets more; no stage for a key in no project. Two live items with one ID are both judged.
    /// </summary>
    internal IReadOnlyList<JudgedItem> JudgedIn { get; }

    /// <summary>One answer to several requests made together, such as each key of a command or each field of an item to be moved.</summary>
    /// <param name="requests">The requests.</param>
    /// <param name="now">The time.</param>
    /// <returns>The strictest of their answers; <see cref="AccessRule.Block"/> for none.</returns>
    public static AccessDecision DecideAll(IEnumerable<AccessRequest> requests, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return LinkedAccess.Strictest(requests.Select(request => request.Decide(now)));
    }

    /// <summary>The answer. Making and replacing secrets ask at most, whatever the sentences say, for no screen says that a yes would cover them.</summary>
    /// <param name="now">The time, which ends a sentence that holds until one.</param>
    /// <returns>The answer; <see cref="AccessRule.Block"/> where no sentence covers it.</returns>
    public AccessDecision Decide(DateTimeOffset now) =>
        _access.Decide(this, now) is var decided && decided.Answer == AccessRule.Allow && (Action is AccessActions.Make or AccessActions.Replace) ? decided with { Answer = AccessRule.Ask } : decided;

    /// <summary>How much of the item the asker knows, whatever it asks to do: the most any stage judged shows, unless every one says never.</summary>
    /// <param name="now">The time.</param>
    /// <returns>How much, and the deciding sentence's ID.</returns>
    public (Sight Sight, string? By) Sees(DateTimeOffset now) => _access.Sees(this, now);
}

/// <summary>The answer to a request and the sentence it came from.</summary>
/// <param name="Answer">The answer.</param>
/// <param name="By">The deciding sentence's ID, or null when none decided.</param>
public sealed record AccessDecision(AccessRule Answer, string? By)
{
    /// <summary>Whether it is refused since values may not be read into the conversation, whatever else is said.</summary>
    public bool IsReadingOff { get; init; }

    /// <summary>The field the value asked for fills in, where that decided it; null where the value itself did.</summary>
    public RequestSubject? FilledIn { get; init; }
}
