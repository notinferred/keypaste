using Keypaste.Core.Clients;

namespace Keypaste.Core.Agents;

/// <summary>What an agent asks for.</summary>
public enum AskedFor
{
    /// <summary>Run a command that has the keys.</summary>
    Command = 0,

    /// <summary>Get the value itself.</summary>
    Read = 1,

    /// <summary>Have the person type a key that isn't saved.</summary>
    Add = 2,

    /// <summary>Save a key it sends.</summary>
    Save = 3,

    /// <summary>Mark that an item needs updating. It is only recorded, so only a program the agent's yeses don't count for has a card for it, and it isn't made where the person refuses changes.</summary>
    MarkForUpdate = 4,

    /// <summary>Send an item to Trash.</summary>
    Trash = 5,

    /// <summary>Delete an item with no way back.</summary>
    DeleteForever = 6,

    /// <summary>Use something it described and can't see, which the person picks.</summary>
    Pick = 7,

    /// <summary>Mark an item as expired, which takes nothing away and says that its value is no longer good.</summary>
    Expire = 8,

    /// <summary>Get the value of one of several items of the name it asked for, which the person picks.</summary>
    PickToRead = 9,

    /// <summary>Take that mark off, by the same rules.</summary>
    ClearForUpdate = 10,
}

/// <summary>An environment of a project, as a card names it and as a sentence does.</summary>
/// <param name="Project">The project's name.</param>
/// <param name="Environment">The environment's name.</param>
/// <param name="ProjectId">The project's ID.</param>
/// <param name="EnvironmentId">The environment's ID.</param>
public sealed record AskedPlace(string Project, string Environment, string ProjectId, string EnvironmentId)
{
    /// <summary>The place as a request names it.</summary>
    public KeyStage Stage => new(Project, Environment);

    /// <summary>The tags an item made here gets.</summary>
    internal IReadOnlyList<string> Tags => ProjectTag.TryFor(Project, Environment, out var tag, out _) ? [tag] : [];
}

/// <summary>One key a request is about.</summary>
/// <param name="Name">What the agent gets it as, such as a variable's name.</param>
/// <param name="Title">The item's title.</param>
/// <param name="Item">The item's UUID as hex, or null for one not made yet.</param>
/// <param name="Field">Its field.</param>
/// <param name="Kind">The kind of value it holds.</param>
public sealed record AskedKey(string Name, string Title, string? Item, RequestSubject Field, RuledType Kind)
{
    /// <summary>Where the person keeps it, such as its folder, to tell two of one title apart.</summary>
    public string Where { get; init; } = string.Empty;

    /// <summary>Whether another item in the vault has its title, so a line that says no environment names its folder.</summary>
    public bool HasNamesake { get; init; }

    /// <summary>Whether another item in its environment has its title, so its folder is named beside the environment too.</summary>
    public bool HasNamesakeThere { get; init; }

    /// <summary>The environment it is in, where a request is about keys from more than one; null for the request's own (<see cref="AgentAsk.In"/>).</summary>
    public AskedPlace? In { get; init; }

    /// <summary>The other environments its item is in, for a request that changes the item in all of them.</summary>
    public IReadOnlyList<AskedPlace> Elsewhere { get; init; } = [];

    /// <summary>Whether its field is the only secret in its item, so the item's title alone says which value it is. Unless that is known, the field is named.</summary>
    public bool IsOnlySecret { get; init; }

    /// <summary>When it was last used, for the values of one key that the person switches or picks between.</summary>
    public DateTimeOffset? LastUsed { get; init; }

    /// <summary>When its item expires or expired, or null for one with no such date.</summary>
    public DateTimeOffset? Expires { get; init; }

    /// <summary>The path of the folder an item not made yet is to be made in; empty at the top of the vault.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>Whether the person marked it "not secret" and this computer has confirmed that (<see cref="Projects.NotSecretKeys"/>).</summary>
    public bool IsNotSecret { get; init; }
}

/// <summary>
/// One request an agent makes. What its card says (<see cref="AskWords"/>), the sentences an Always allow writes (<see cref="AgentYes"/>)
/// and the line in Activity are all made from it, so none can say what the others don't.
/// </summary>
/// <param name="Who">Who asks: one agent, or all agents for one without a name of its own.</param>
/// <param name="Agent">What the agent is called, as keypaste knows it, or as it names itself.</param>
/// <param name="For">What it asks for.</param>
/// <param name="Keys">The keys it is about; for a pick those the person picks from. What a card names one key for has one.</param>
public sealed record AgentAsk(Who Who, string Agent, AskedFor For, IReadOnlyList<AskedKey> Keys)
{
    /// <summary>What it asks for.</summary>
    public AskedFor For { get; init => field = Carries(value, Keys) ? value : throw Several; } = Carries(For, Keys) ? For : throw Several;

    /// <summary>The keys it is about.</summary>
    public IReadOnlyList<AskedKey> Keys { get; init => field = Carries(For, value) ? value : throw Several; } = Keys;

    /// <summary>The tool's ID in <see cref="Clients.McpClientCatalog"/>, whose own mark the card draws, or null for one it doesn't know.</summary>
    public string? Tool { get; init; }

    /// <summary>The environment the keys are in, or are to be in; null for a key in no project.</summary>
    public AskedPlace? In { get; init; }

    /// <summary>Who made the program that asks.</summary>
    public AgentMaker Maker { get; init; } = AgentMaker.Unknown;

    /// <summary>Whose Allows end when the run that asks does, since nobody can check who made it; none for any other.</summary>
    public IReadOnlyList<Who> EndWithItsRun { get; init; } = [];

    /// <summary>The command.</summary>
    public string What { get; init; } = string.Empty;

    /// <summary>The folder a command runs in, as the person reads it, such as <c>~/code/shopfront</c>.</summary>
    public string Folder { get; init; } = string.Empty;

    /// <summary>The day an item is to be marked as expired on, or null for now.</summary>
    public DateOnly? Expires { get; init; }

    /// <summary>The agent's own words for why, which nothing checks.</summary>
    public string Reason { get; init; } = string.Empty;

    /// <summary>The service that issues the key, by its name, or null when none is known.</summary>
    public string? IssuedBy { get; init; }

    /// <summary>Another environment that has a value for a key that isn't saved, whose value the person can use.</summary>
    public string? AlsoIn { get; init; }

    /// <summary>
    /// For a save, whether its key has a value already, which the new one would replace; for one the person types, the same. It is looked up
    /// in the vault and never taken from the agent; null, for nobody looked, counts as yes for a save, so it asks as a replacement.
    /// </summary>
    public bool? KeyHasValue { get; init; }

    /// <summary>For a save, what a yes does to a database's address, which is written from the field.</summary>
    public AddressChange Address { get; init; }

    /// <summary>When it asked.</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>How many days before its expiry a key is said to expire soon, as Settings reminds of it; with 0 only one that has expired is.</summary>
    public int ExpiryReminderDays { get; init; } = Settings.AppSettings.DefaultExpiryReminderDays;

    /// <summary>What Always allow would answer from then on; nothing where a yes is only ever for this one time.</summary>
    public AccessActions Lasting => For switch
    {
        AskedFor.Command or AskedFor.Pick => AccessActions.Commands,
        AskedFor.Read when Keys.Count == 1 => AccessActions.Read,
        AskedFor.PickToRead => AccessActions.Read,
        AskedFor.Save when !IsOverAKey => AccessActions.Save,
        _ => AccessActions.None,
    };

    /// <summary>The one thing it asks to do, as the sentences are asked about it.</summary>
    public AccessActions Doing => For switch
    {
        AskedFor.Command or AskedFor.Pick => AccessActions.Commands,
        AskedFor.Add when IsOverAKey => AccessActions.Replace,
        AskedFor.Add => AccessActions.Make,
        AskedFor.MarkForUpdate or AskedFor.ClearForUpdate or AskedFor.Trash or AskedFor.Expire => AccessActions.Edit,
        AskedFor.DeleteForever => AccessActions.DeleteForever,
        AskedFor.Read or AskedFor.PickToRead => AccessActions.Read,
        AskedFor.Save when IsOverAKey => AccessActions.Replace,
        _ => Lasting,
    };

    /// <summary>This request once the person picked one of its keys.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The request for that key alone.</returns>
    public AgentAsk Picked(AskedKey key) => this with { For = For == AskedFor.PickToRead ? AskedFor.Read : For, Keys = [key] };

    /// <summary>Whether the person picks one of its keys.</summary>
    public bool IsPick => For is AskedFor.Pick or AskedFor.PickToRead;

    /// <summary>
    /// The answer to it. Marking an item, as expired or for an update, asks at most, for no setting says that a yes would cover it. A save over a
    /// key that is there both saves and replaces, so the stricter of the two holds.
    /// </summary>
    /// <param name="access">What decides.</param>
    /// <param name="now">The time.</param>
    /// <returns>The strictest answer for its keys.</returns>
    public AccessDecision Decide(LinkedAccess access, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(access);
        AccessActions[] parts = IsOverAKey ? [AccessActions.Save, Doing] : [Doing];
        var decided = AccessRequest.DecideAll(parts.SelectMany(part => Requests(access, part)), now);
        return decided.Answer == AccessRule.Allow && For is AskedFor.MarkForUpdate or AskedFor.ClearForUpdate or AskedFor.Expire ? decided with { Answer = AccessRule.Ask } : decided;
    }

    /// <summary>The answer for doing something else with the same keys.</summary>
    internal AccessDecision Decide(LinkedAccess access, AccessActions action, DateTimeOffset now) =>
        AccessRequest.DecideAll(Requests(access, action), now);

    /// <summary>The environments its keys are in, each once.</summary>
    internal IReadOnlyList<AskedPlace> Places => [.. Keys.Select(PlaceOf).DefaultIfEmpty(In).OfType<AskedPlace>().Distinct()];

    /// <summary>Whether its keys are from more places than a card's line can name, two environments, so Details says of each where it is.</summary>
    internal bool IsMixed => Keys.Select(PlaceOf).Distinct().Count() is var places && places > (Keys.Any(key => PlaceOf(key) is null) ? 1 : 2);

    /// <summary>The environment a key is in, or null for one in no project.</summary>
    internal AskedPlace? PlaceOf(AskedKey key) => key.In ?? In;

    /// <summary>What a key goes by in the vault, which is never what the agent calls it.</summary>
    internal VaultName NameOf(AskedKey key) => VaultName.Of(key, PlaceOf(key) is not null);

    /// <summary>Whether a yes puts a new value in place of the one that is there.</summary>
    public bool IsOverAKey => For switch { AskedFor.Save => KeyHasValue != false, AskedFor.Add => KeyHasValue == true, _ => false };

    private static ArgumentException Several => new("Only a command, a read and a pick are about several keys.", nameof(Keys));

    private static bool Carries(AskedFor asked, IReadOnlyList<AskedKey>? keys) =>
        keys is null or { Count: < 2 } || asked is AskedFor.Command or AskedFor.Read or AskedFor.Pick or AskedFor.PickToRead;

    private IEnumerable<AccessRequest> Requests(LinkedAccess access, AccessActions action) => Keys.Select(key => Request(access, key, action)).OfType<AccessRequest>();

    private AccessRequest? Request(LinkedAccess access, AskedKey key, AccessActions action) =>
        key.Item is { } item
            ? access.Request(Who, action, item, key.Field, key.Kind, PlaceOf(key)?.Stage, key.IsNotSecret)
            : access.RequestForNewItem(Who, action, key.Field, key.Kind, PlaceOf(key)?.Tags ?? [], access.FoldersNamed(key.Folder));
}
