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

/// <summary>Stages by kind, in every project.</summary>
public enum StageKind
{
    /// <summary>Every stage of every project.</summary>
    Any = 0,

    /// <summary>Those that are not production.</summary>
    Development = 1,

    /// <summary>Those whose name is production's (<see cref="EnvProfileNames.IsProtected"/>).</summary>
    Production = 2,
}

/// <summary>Where a sentence applies. Each part that is set narrows it, and one with none set is everywhere.</summary>
public sealed record AccessPlace
{
    private readonly string? _item;
    private readonly string? _folder;

    /// <summary>Everywhere.</summary>
    public static AccessPlace Everywhere { get; } = new();

    /// <summary>One vault, by its key.</summary>
    public string? Vault { get; init; }

    /// <summary>One project, by name. The sentence's <see cref="AccessStatement.Links"/> hold the ID it is found by, whatever it is called.</summary>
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
    /// tag becomes that <see cref="Project"/> once <see cref="AccessMap.Follow"/> has read it, so it never passes to another under the name.
    /// </summary>
    public string? Pattern { get; init; }

    /// <summary>Whether the parts fit together: a stage is a project's, and a field an item's.</summary>
    internal bool IsWhole => (Stage is null || Project is not null) && (Field is null || Item is not null);
}

/// <summary>What a sentence naming a project or stage was last found to mean in one vault.</summary>
/// <param name="Vault">The vault's key.</param>
/// <param name="Project">The project's name there when last found.</param>
/// <param name="Stage">The stage's name there when last found, or null for a sentence about the whole project.</param>
public sealed record PlaceLink(string Vault, string Project, string? Stage)
{
    /// <summary>The project's ID, or null while no record gives it one.</summary>
    public string? ProjectId { get; init; }

    /// <summary>The stage's ID, or null while no record gives it one.</summary>
    public string? StageId { get; init; }

    /// <summary>The items in the place when last found. A place that shares none of them now is another one under the same name.</summary>
    public IReadOnlyList<string> Items { get; init; } = [];

    /// <summary>Items an ask or never still covers though the place they were in is gone or is another one now.</summary>
    public IReadOnlyList<string> Held { get; init; } = [];

    /// <summary>The whole project's items when a yes last found it, which tell it from one made later even where the yes is about a stage with none.</summary>
    public IReadOnlyList<string> ProjectItems { get; init; } = [];

    /// <summary>Every item an ask or never has covered, which it knows again under a name the place had before.</summary>
    public IReadOnlyList<string> Had { get; init; } = [];

    /// <summary>The project's names before this one, which an item restored from Trash or a copy synced later may still carry.</summary>
    public IReadOnlyList<string> FormerProjects { get; init; } = [];

    /// <summary>The stage's names before this one.</summary>
    public IReadOnlyList<string> FormerStages { get; init; } = [];

    /// <summary>The project's stages when last found, which <see cref="Held"/> never reaches into for a sentence about one stage.</summary>
    public IReadOnlyList<string> KnownStages { get; init; } = [];

    /// <summary>Whether the place a yes was given for is gone, which ends it for good.</summary>
    public bool Ended { get; init; }
}

/// <summary>What every sentence has: who it is for, where, and an ID that stays its own.</summary>
/// <param name="Id">Its ID, which a decision names it by.</param>
/// <param name="Agent">The agent it is an override for, or null for all agents.</param>
/// <param name="Place">Where.</param>
public abstract record AccessStatement(string Id, string? Agent, AccessPlace Place)
{
    /// <summary>Whether keypaste supplied it, so anything the person wrote beats it.</summary>
    public bool IsDefault { get; init; }

    /// <summary>What <see cref="AccessPlace.Project"/> means in each vault it was found in.</summary>
    public IReadOnlyList<PlaceLink> Links { get; init; } = [];

    /// <summary>A new random ID.</summary>
    /// <returns>Sixteen lower-case hex characters.</returns>
    public static string NewId() => RandomNumberGenerator.GetHexString(16, lowercase: true);
}

/// <summary>One sentence about access: who may do what, where, with which kind of value, and whether they are asked.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Agent">The agent it is an override for, or null for all agents.</param>
/// <param name="Actions">What it is about.</param>
/// <param name="Place">Where.</param>
/// <param name="Kind">The kind of value, or null for every kind; a yes or an ask reaches a <see cref="RuledType.NamedOnly"/> kind only by naming it.</param>
/// <param name="Answer"><see cref="AccessRule.Allow"/> is without asking, and <see cref="AccessRule.Block"/> is never.</param>
public sealed record AccessSentence(string Id, string? Agent, AccessActions Actions, AccessPlace Place, RuledType? Kind, AccessRule Answer)
    : AccessStatement(Id, Agent, Place);

/// <summary>One sentence about what an agent can see.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Agent">The agent it is an override for, or null for all agents.</param>
/// <param name="Place">Where.</param>
/// <param name="Sight">How much it knows there.</param>
public sealed record SightSentence(string Id, string? Agent, AccessPlace Place, Sight Sight) : AccessStatement(Id, Agent, Place);

/// <summary>When one agent, or all of them, may suggest a setting.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Agent">The agent it is an override for, or null for all agents.</param>
/// <param name="When">When.</param>
public sealed record SuggestSentence(string Id, string? Agent, SuggestWhen When);

/// <summary>One stage of a project a key is used in.</summary>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage.</param>
public sealed record KeyStage(string Project, string Stage)
{
    /// <summary>Whether it is a production stage.</summary>
    public bool IsProduction => EnvProfileNames.IsProtected(Stage);
}

/// <summary>One request, as sentences are read against it: one action on one field of one item, or on one an item is to be made for.</summary>
/// <param name="Agent">The asking agent's name, or null when it has none.</param>
/// <param name="Action">The one thing asked for.</param>
/// <param name="Vault">The vault's key.</param>
/// <param name="Item">The item's UUID as hex, or null for one not made yet.</param>
/// <param name="Field">The field.</param>
/// <param name="Kind">The kind of value it holds.</param>
public sealed record AccessRequest(string? Agent, AccessActions Action, string Vault, string? Item, RequestSubject Field, RuledType Kind)
{
    /// <summary>The item's name, which a pattern is matched with, or null for one not made yet.</summary>
    public EntryName? Name { get; init; }

    /// <summary>The item's own tags, or those it is to be made with.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>The UUIDs of the folders it is in as hex, the innermost first.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    /// <summary>The stage the agent asked for the key in, or null when it named none.</summary>
    public KeyStage? AskedIn { get; init; }

    /// <summary>
    /// The stages it is judged in: the one asked for, or every stage the key is in when none was named or the key isn't in the one
    /// that was, so neither gets more. One null for a key in no project.
    /// </summary>
    internal IReadOnlyList<KeyStage?> JudgedIn
    {
        get
        {
            List<KeyStage?> stages = [.. Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new KeyStage(tag.Project!, tag.Environment!)).Distinct()];
            return stages.Count == 0 ? [null] : AskedIn is not null && stages.Contains(AskedIn) ? [AskedIn] : stages;
        }
    }
}

/// <summary>The answer to a request and the sentence it came from.</summary>
/// <param name="Answer">The answer.</param>
/// <param name="By">The deciding sentence's ID, or null when none decided.</param>
public sealed record AccessDecision(AccessRule Answer, string? By);
