using System.Numerics;
using Keypaste.Core.Projects;

namespace Keypaste.Core.Agents;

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

/// <summary>When an agent may suggest a setting. Only <see cref="Never"/> can be enforced: for the rest keypaste has the agent's word.</summary>
public enum SuggestWhen
{
    /// <summary>Once the person brought it up.</summary>
    BroughtUp = 0,

    /// <summary>Also on its own.</summary>
    Anytime = 1,

    /// <summary>Refused, and nothing opens.</summary>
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

    /// <summary>The agent asking through a bridge; one without a name of its own is held to what all agents are.</summary>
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

    /// <summary>When keypaste locks, which <see cref="AccessSentences.Lasting"/> is told of.</summary>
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

    /// <summary>Those whose name is production's (<see cref="EnvProfileNames.IsProtected"/>), and those the person put there (<see cref="AccessSentences.ProductionStages"/>).</summary>
    Production = 2,
}

/// <summary>Where a sentence applies. Each part that is set narrows it, and one with none set is everywhere.</summary>
public sealed record AccessPlace
{
    private readonly string? _item;
    private readonly string? _folder;

    /// <summary>Everywhere.</summary>
    public static AccessPlace Everywhere { get; } = new();

    /// <summary>One vault, by <see cref="LinkedAccess.Vault"/>.</summary>
    public string? Vault { get; init; }

    /// <summary>
    /// Everything the asker can see, in <see cref="Vault"/> or in every vault, so it grows with that. It lies just inside the vault or
    /// everywhere, and every narrower place lies inside it. No other part goes with it.
    /// </summary>
    public bool InSight { get; init; }

    /// <summary>One project, by name. The sentence's <see cref="AccessStatement.Links"/> hold the ID it is found by, whatever it is called. A yes is about one vault's project, so it needs <see cref="Vault"/> too.</summary>
    public string? Project { get; init; }

    /// <summary>One stage of <see cref="Project"/>, by name, found as the project is.</summary>
    public string? Stage { get; init; }

    /// <summary>Stages of one kind.</summary>
    public StageKind? Stages { get; init; }

    /// <summary>One folder and those inside it, by the group's UUID as hex.</summary>
    public string? Folder
    {
        get => _folder;
        init => _folder = value?.ToLowerInvariant();
    }

    /// <summary>One item, by its UUID as hex.</summary>
    public string? Item
    {
        get => _item;
        init => _item = value?.ToLowerInvariant();
    }

    /// <summary>One field of <see cref="Item"/>.</summary>
    public RequestSubject? Field { get; init; }

    /// <summary>
    /// What one <c>--expose</c> pattern reaches, kept as the pattern since it also covers items added later. One that names a project by its
    /// tag becomes that <see cref="Project"/> once <see cref="LinkedAccess.Read"/> has read it, so it never passes to another under the name.
    /// </summary>
    public string? Pattern { get; init; }

    /// <summary>Whether it has a part narrower than a vault.</summary>
    internal bool IsPartOfAVault => Project is not null || Stages is not null || Folder is not null || Item is not null || Pattern is not null;

    /// <summary>Whether the parts fit together: a stage a project's, a field an item's, and what is in sight or in a folder goes by that alone.</summary>
    internal bool IsWhole =>
        (Stage is null || Project is not null) && (Field is null || Item is not null)
        && !(InSight && IsPartOfAVault) && (Folder is null || Project is null);
}

/// <summary>What a sentence about a project, a stage or a folder was found to mean in one vault, which finds it again and is kept with it.</summary>
/// <param name="Vault">The vault, by <see cref="LinkedAccess.Vault"/>.</param>
/// <param name="Project">The project's name when last found, or null for a folder.</param>
/// <param name="Stage">The stage's name when last found, or null for the whole project.</param>
public sealed record PlaceLink(string Vault, string? Project, string? Stage)
{
    /// <summary>The project's ID, or null while no record gives it one, which only an ask or never does without.</summary>
    public string? ProjectId { get; init; }

    /// <summary>The stage's ID, or null while no record gives it one.</summary>
    public string? StageId { get; init; }

    /// <summary>The project's last deletion then (<see cref="ProjectRecord.Life"/>): another one since means that the project is gone.</summary>
    public string? Life { get; init; }

    /// <summary>For an ask or never, the items it covers and those in Trash it covered.</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>For an ask or never, the project's names before this one, which an item restored from Trash or a copy synced later may still carry.</summary>
    public IReadOnlyList<string> FormerProjects { get; init; } = [];

    /// <summary>For an ask or never, the stage's names before this one.</summary>
    public IReadOnlyList<string> FormerStages { get; init; } = [];

    /// <summary>For an ask or never about a stage, the project's stages when the stage last had a key; its keys in any other since are in the stage under a new name.</summary>
    public IReadOnlyList<string> KnownStages { get; init; } = [];

    /// <summary>Whether the project is gone, which ends a yes for good and leaves an ask or never on the items it had.</summary>
    public bool IsLost { get; init; }

    /// <summary>Whether a later sentence took this one's place in this vault alone.</summary>
    public bool IsReplaced { get; init; }

    /// <inheritdoc/>
    public bool Equals(PlaceLink? other) =>
        other is not null
        && (Vault, Project, Stage, ProjectId, StageId, Life) == (other.Vault, other.Project, other.Stage, other.ProjectId, other.StageId, other.Life)
        && (IsLost, IsReplaced) == (other.IsLost, other.IsReplaced)
        && Items.SequenceEqual(other.Items, StringComparer.Ordinal)
        && FormerProjects.SequenceEqual(other.FormerProjects, StringComparer.Ordinal)
        && FormerStages.SequenceEqual(other.FormerStages, StringComparer.Ordinal)
        && KnownStages.SequenceEqual(other.KnownStages, StringComparer.Ordinal);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Vault, Project, Stage, ProjectId, StageId, Life, IsLost, Items.Count);
}

/// <summary>What every sentence has: who it is for, where, and an ID that stays its own.</summary>
/// <param name="Id">Its ID, which a decision names it by.</param>
/// <param name="Who">Who it is for.</param>
/// <param name="Place">Where, as it was written; <see cref="LinkedAccess.PlaceOf"/> names a project as it is called now.</param>
public abstract record AccessStatement(string Id, Who Who, AccessPlace Place)
{
    /// <summary>Whether keypaste supplied it, so anything the person wrote beats it.</summary>
    public bool IsDefault { get; init; }

    /// <summary>When it stops holding, or null for no end.</summary>
    public AccessEnd? End { get; init; }

    /// <summary>What its project, stage or folder was last found to be in each vault it was found in.</summary>
    public IReadOnlyList<PlaceLink> Links { get; init; } = [];

    /// <summary>For one about every vault, whether a later sentence took its place wherever the name in <see cref="Place"/> is meant, so that only <see cref="Links"/> are left.</summary>
    public bool IsNameReplaced { get; init; }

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
    : AccessStatement(Id, Who, Place);

/// <summary>One sentence about what an agent can see.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Who">Who it is for.</param>
/// <param name="Place">Where.</param>
/// <param name="Sight">How much it knows there.</param>
public sealed record SightSentence(string Id, Who Who, AccessPlace Place, Sight Sight) : AccessStatement(Id, Who, Place);

/// <summary>When one agent, or all of them, may suggest a setting.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Who">Who it is for.</param>
/// <param name="When">When.</param>
public sealed record SuggestSentence(string Id, Who Who, SuggestWhen When);

/// <summary>One stage of a project a key is used in.</summary>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage.</param>
public sealed record KeyStage(string Project, string Stage);

/// <summary>A kind of value one field holds, or held.</summary>
/// <param name="Item">The item's UUID as hex, lower-case.</param>
/// <param name="Field">The field.</param>
/// <param name="Kind">The kind.</param>
public sealed record FieldKind(string Item, RequestSubject Field, RuledType Kind);

/// <summary>
/// One request: one action on one field of one item, or on one an item is to be made for. Only <see cref="LinkedAccess"/> makes one, and
/// what made it decides it, so sentences and places read at different moments never meet.
/// </summary>
public sealed class AccessRequest
{
    private readonly LinkedAccess _access;

    internal AccessRequest(LinkedAccess access, Who who, AccessActions action, IReadOnlyList<MappedItem> items, RequestSubject field, RuledType kind, KeyStage? askedIn)
    {
        ArgumentNullException.ThrowIfNull(who);
        ArgumentNullException.ThrowIfNull(field);

        if (!BitOperations.IsPow2((int)action))
        {
            throw new ArgumentException("a request is about one action", nameof(action));
        }

        (_access, Who, Action, Field, Kind) = (access, who, action, field, kind);
        JudgedIn = [.. items.SelectMany(item => askedIn is not null && StagesOf(item).Contains(askedIn) ? [(item, askedIn)] : StagesOf(item).Select(stage => (item, stage)))];
    }

    /// <summary>Every stage an item is in, or one null for none.</summary>
    internal static List<KeyStage?> StagesOf(MappedItem item)
    {
        List<KeyStage?> stages = [.. item.Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new KeyStage(tag.Project!, tag.Environment!)).Distinct()];
        return stages.Count == 0 ? [null] : stages;
    }

    internal Who Who { get; }

    internal AccessActions Action { get; }

    internal RequestSubject Field { get; }

    internal RuledType Kind { get; }

    /// <summary>
    /// What it is judged as: the item, with an empty ID for one not made yet, in the stage asked for, or in every stage it is in when none
    /// was named or it isn't in the one that was, so neither gets more; no stage for a key in no project. Two live items with one ID are both judged.
    /// </summary>
    internal IReadOnlyList<(MappedItem Item, KeyStage? Stage)> JudgedIn { get; }

    /// <summary>One answer to several requests made together, such as each key of a command or each field of an item to be moved.</summary>
    /// <param name="requests">The requests.</param>
    /// <param name="now">The time.</param>
    /// <returns>The strictest of their answers; <see cref="AccessRule.Block"/> for none.</returns>
    public static AccessDecision DecideAll(IEnumerable<AccessRequest> requests, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(requests);
        return LinkedAccess.Strictest(requests.Select(request => request.Decide(now)));
    }

    /// <summary>The answer.</summary>
    /// <param name="now">The time, which ends a sentence that holds until one.</param>
    /// <returns>The answer; <see cref="AccessRule.Block"/> where no sentence covers it.</returns>
    public AccessDecision Decide(DateTimeOffset now) => _access.Decide(this, now);

    /// <summary>How much of the item the asker knows, whatever it asks to do: the most any stage judged shows, unless every one says never.</summary>
    /// <param name="now">The time.</param>
    /// <returns>How much, and the deciding sentence's ID.</returns>
    public (Sight Sight, string? By) Sees(DateTimeOffset now) => _access.Sees(this, now);
}

/// <summary>The answer to a request and the sentence it came from.</summary>
/// <param name="Answer">The answer.</param>
/// <param name="By">The deciding sentence's ID, or null when none decided.</param>
public sealed record AccessDecision(AccessRule Answer, string? By);
