namespace Keypaste.Access;

/// <summary>One switch as a page shows it.</summary>
/// <param name="Kind">Which switch.</param>
/// <param name="State">Whether it is on.</param>
/// <param name="On">How many are on: of projects, those chosen; of <see cref="ScopeKind.Everything"/>, the switches; otherwise the items it lets the agent find.</param>
/// <param name="Of">How many there are.</param>
public sealed record ScopeSwitch(ScopeKind Kind, SwitchState State, int On, int Of)
{
    /// <summary>What tells it from the other rows, whatever its state is.</summary>
    public string Key => $"{Kind}";

    /// <summary>Whether it is for what is added later too: every project, or everything.</summary>
    public bool IsForLater { get; init; }
}

/// <summary>A project the person can tick.</summary>
/// <param name="Id">Its ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsOn">Whether the agent can find what is in it.</param>
public sealed record ScopeProject(string Id, string Name, bool IsOn);

/// <summary>A folder or item the person picked.</summary>
/// <param name="Id">Its UUID as hex.</param>
/// <param name="Name">Its name, or null where it is gone from the vault.</param>
/// <param name="IsFolder">Whether it is a folder.</param>
public sealed record ScopePick(string Id, string? Name, bool IsFolder)
{
    /// <summary>What tells it from the other rows.</summary>
    public string Key => $"{(IsFolder ? "folder" : "item")} {Id}";
}

/// <summary>
/// What one agent, or all of them, can find, as the person switches it. Each change is made of the sentences that hold when it is saved, and
/// gives back the very sentences it was given where nothing can be written. A change on the page of an agent that follows all agents gives it a
/// scope of its own, which starts as what it could find until then and from there on no longer follows theirs.
/// </summary>
/// <param name="reader">What decides.</param>
/// <param name="who">Whose page it is: one agent, or all agents.</param>
/// <param name="contents">What the vault holds, which the counts are of.</param>
/// <param name="now">The time.</param>
public sealed class AgentScopePage(IAccessReader reader, Who who, VaultContents contents, DateTimeOffset now)
{
    /// <summary>Whose page it is.</summary>
    public Who Who => who;

    /// <summary>Whether a change can be written: until the person says which vault this is, nothing is.</summary>
    public bool CanChange => throw Pending;

    /// <summary>Whether the agent has a scope of its own. All agents always do.</summary>
    public bool IsOwn => throw Pending;

    /// <summary>Every switch, in the order it is shown, <see cref="ScopeKind.ReadValues"/> last.</summary>
    public IReadOnlyList<ScopeSwitch> Switches => throw Pending;

    /// <summary>The vault's projects, by name.</summary>
    public IReadOnlyList<ScopeProject> Projects => throw Pending;

    /// <summary>The folders and items the person picked, the folders first, by name.</summary>
    public IReadOnlyList<ScopePick> Picks => throw Pending;

    /// <summary>The sentences once a switch is on or off. What was turned off asks again once it is turned on.</summary>
    /// <param name="kind">The switch. Turning <see cref="ScopeKind.Everything"/> off leaves only what the person picked.</param>
    /// <param name="isOn">Whether it is on.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Turn(ScopeKind kind, bool isOn) => throw Pending;

    /// <summary>The sentences once it can find what is in some projects, or in all of them.</summary>
    /// <param name="projects">The IDs of those chosen, or null for all, those added later included.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Choose(IReadOnlyCollection<string>? projects) => throw Pending;

    /// <summary>The sentences once it can find a folder or an item the person picked.</summary>
    /// <param name="folders">The UUIDs of folders, as hex.</param>
    /// <param name="items">The UUIDs of items, as hex.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Pick(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> items) => throw Pending;

    /// <summary>The sentences once a picked folder or item is picked no more.</summary>
    /// <param name="pick">The folder or item.</param>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> Remove(ScopePick pick) => throw Pending;

    /// <summary>The sentences once the agent has no scope of its own and finds what all agents do.</summary>
    /// <returns>The change.</returns>
    public Func<LinkedAccess, AccessSentences> FollowAll() => throw Pending;

    private NotImplementedException Pending => new(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{reader.Current.Vault} {contents.Items.Count} {now:O}"));
}
