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

    /// <summary>When what goes unasked there ends, or null for when the person changes it; of several ends the first.</summary>
    public AccessEnd? End { get; init; }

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

    /// <summary>The narrower Asks. On the page of one agent that changes the answer for that agent alone, also where all agents' says to ask.</summary>
    Asks = 1,

    /// <summary>On the page of all agents, what one agent alone has there that isn't a Never.</summary>
    Agents = 2,
}

/// <summary>What another answer for a row comes to, worked out before it is kept.</summary>
/// <param name="Write">Makes the new sentences from those that hold when it is saved; it gives back the very sentences it was given where nothing can be written.</param>
/// <param name="Asks">The narrower settings that still ask.</param>
/// <param name="Nevers">The narrower settings that still refuse.</param>
/// <param name="Agents">On the page of all agents, the names of the agents whose own answer stays there.</param>
public sealed record AccessChange(Func<LinkedAccess, AccessSentences> Write, IReadOnlyList<AccessLeft> Asks, IReadOnlyList<AccessLeft> Nevers, IReadOnlyList<string> Agents);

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
    /// <summary>Whose page it is.</summary>
    public Who Who => who;

    /// <summary>Whether a change can be written: until the person says which vault this is, nothing is.</summary>
    public bool CanChange => throw Pending;

    /// <summary>
    /// The rows that always show: everything, all projects, production, each project, each kind the agent can find something of, private keys
    /// and passkeys, reading while it is on, changes, then each setting no other row is about.
    /// </summary>
    /// <returns>The rows.</returns>
    public IReadOnlyList<AccessNode> Top() => throw Pending;

    /// <summary>The rows under one, read only when it is opened.</summary>
    /// <param name="row">A row of this page.</param>
    /// <returns>Its rows, none for one without parts.</returns>
    public IReadOnlyList<AccessNode> Under(AccessNode row) => throw Pending;

    /// <summary>What a change of a row covers.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The counts.</returns>
    public AccessCover Covers(AccessNode row) => throw Pending;

    /// <summary>What another answer for a row comes to.</summary>
    /// <param name="row">The row.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="end">When it ends, or null for when the person changes it.</param>
    /// <param name="replacing">What it replaces besides; the same change with this is the second press of a menu that named what stays.</param>
    /// <returns>The change and what it leaves.</returns>
    public AccessChange Change(AccessNode row, AccessRule answer, AccessEnd? end = null, AccessReplacing replacing = AccessReplacing.None) => throw Pending;

    /// <summary>The sentences once nothing is said of a row, so it goes by something wider, on the page of one agent also by all agents'.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Clear(AccessNode row) => throw Pending;

    private NotImplementedException Pending => new(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{reader.Current.Vault} {contents.Items.Count} {now:O}"));
}
