using Keypaste.Local;

namespace Keypaste.Messages.Ipc;

/// <summary>What the bridge is asking the approver for.</summary>
public enum ApproverMessageKind
{
    /// <summary>Not a message this version understands.</summary>
    Unknown = 0,

    /// <summary>The entry names the bridge may show an agent.</summary>
    Names = 1,

    /// <summary>One field of one entry, subject to a human saying yes.</summary>
    Credential = 2,

    /// <summary>Binds a connection to the session holding a named vault.</summary>
    Attach = 3,

    /// <summary>Asks the owner to lock now.</summary>
    Lock = 7,
    /// <summary>An agent's command to start with approved secrets in its environment.</summary>
    Run = 10,
    /// <summary>Withdraws the request a connection is waiting on: the owner still sends its reply, then ends the connection.</summary>
    Withdraw = 11,
    /// <summary>A terminal's edit to the vault's items, which the owner puts to the person and saves.</summary>
    Edit = 14,
    /// <summary>A browser's request to pair, made only on a browser's attachment.</summary>
    BrowserPair = 15,
    /// <summary>A browser's check of a pairing the extension holds, made only on a browser's attachment.</summary>
    BrowserCheck = 16,
    /// <summary>A browser's request for the names of a page's logins, made only on a browser's attachment.</summary>
    BrowserList = 17,
    /// <summary>A browser's request to lock now, made only on a browser's attachment.</summary>
    BrowserLock = 18,

    /// <summary>A change to this computer's agent rules from <c>keypaste agents</c>, which the owner makes and seals.</summary>
    RulesChange = 19,

    /// <summary>An agent's request that the person save a value it never sees.</summary>
    Save = 20,

    /// <summary>An agent's search of the items it may be shown, by text, host, kind, related item or project.</summary>
    Find = 21,

    /// <summary>An agent's linked set: fields of one item and of the items linked to it, released whole after one approval.</summary>
    Set = 22,

    /// <summary>An agent's request that the person allow a change to an item it may see, such as moving it to Trash.</summary>
    ItemChange = 23,

    /// <summary>A browser's request to fill the one login the person picked in a page's list, made only on a browser's attachment.</summary>
    BrowserRelease = 24,

    /// <summary>A browser's request to bring keypaste forward, made only on a browser's attachment.</summary>
    BrowserShow = 25,

    /// <summary>The question of a 1.0.1 or 1.0.2 command line whether an item exists, refused unread (<see cref="ApproverProtocol.EncodeNoLookup"/>).</summary>
    ItemExists = 28,

    /// <summary>A browser's request for a new password at the person's click, made only on a browser's attachment.</summary>
    BrowserGenerate = 29,

    /// <summary>A browser's write of a login a page's form held, as the person answered, made only on a browser's attachment.</summary>
    BrowserSave = 30,

    /// <summary>A browser's request for the one-time code of the login the person picked, made only on a browser's attachment.</summary>
    BrowserCode = 31,

    /// <summary>An agent's request for a value by what it is for, which the person may type when the vault holds none.</summary>
    Value = 32,

    /// <summary>One part of a file a terminal's <c>set --attach</c> sends ahead of its edit, held by the owner only for that edit on the same connection.</summary>
    AttachmentPart = 33,

    /// <summary>A terminal's receipt for a share link the owner handed it in an edit's reply, without which the owner ends the link.</summary>
    ShareReceived = 34,

    /// <summary>The owner telling a peer, before its reply, how many cards are ahead of its request in the waiting line; no request has this kind.</summary>
    Waiting = 35,

    /// <summary>A bridge telling an owner which of the items a search sent it are in the answer the agent gets.</summary>
    Shown = 36,

    /// <summary>A browser asks for the sites where keypaste never offers to save, or adds one.</summary>
    BrowserNeverSites = 37,

    /// <summary>A browser's question whether any login of a page has a one-time code, made only on a browser's attachment.</summary>
    BrowserHasCode = 38,

    /// <summary>A bridge asking the owner whether it may still write the value it was given to its agent.</summary>
    HandOver = 39,
}

/// <summary>Who a bridge says its client is, for display and counting only (THREATS.md T-3).</summary>
/// <param name="Name">What the client called itself, or null.</param>
/// <param name="Version">What version it claimed, or null.</param>
/// <param name="Label">The bridge's raw <c>--client-label</c>, or null.</param>
public sealed record AttachClient(string? Name, string? Version, string? Label)
{
    /// <summary>The name of the folder the agent says it runs in, display only (T-3), or null.</summary>
    public string? Folder { get; init; }

    /// <summary>The longest identity field an attach frame carries.</summary>
    public const int MaximumLength = 64;
}

/// <summary>Asks the owner of a vault to attach this connection to its current session.</summary>
/// <param name="Vault">The vault the bridge was configured with, as an absolute path.</param>
public sealed record AttachRequest(string Vault)
{
    /// <summary>The bridge's client, or null for a runner or <c>lock</c>, which are not counted.</summary>
    public AttachClient? Client { get; init; }

    /// <summary>
    /// The globs the bridge answers with, so the owner can say which entries its agents can see;
    /// null from a runner or an older bridge.
    /// </summary>
    /// <remarks>Display only, like <see cref="Client"/> (THREATS.md T-3): each request carries its own exposure, and that is what is enforced.</remarks>
    public IReadOnlyList<string>? Exposure { get; init; }

    /// <summary>What the connections of one bridge have in common, made up by it at its start, so a request sent again on another of them is known as the same agent's; null from an older bridge.</summary>
    /// <remarks>It lets a bridge reach only answers to its own identical requests, and proves nothing about who it is (THREATS.md T-3).</remarks>
    public string? Bridge { get; init; }

    /// <summary>How long the call this attachment is for has waited for the vault to be unlocked, in whole seconds on the wire, so its agent is answered before the tool ends the call; zero from an older bridge.</summary>
    public TimeSpan Waited { get; init; }

    /// <summary>The process id and start time the bridge found at its input on Windows or Linux. On macOS the owner finds the process itself.</summary>
    public InputPeer? Asker { get; init; }

    /// <summary>
    /// The KeePassXC-Browser build a browser relay attaches for, as its browser named the caller, which makes this a browser's
    /// attachment; null from a bridge, a runner or a terminal.
    /// </summary>
    /// <remarks>Whoever can reach the pipe can name it, as anything can start the relay with it (THREATS.md T-48).</remarks>
    public string? Browser { get; init; }

    /// <summary>Whether this caller is of a version that asks again before an agent gets a value, as every one since that check is; an older one is given none.</summary>
    public bool HandsOver { get; init; } = true;

    /// <summary>Whether it asks again before every value, a set's and a run's too; 1.1.1 asked only about a value given alone, so it is given no set and no run.</summary>
    public bool HandsOverAll { get; init; } = true;

    /// <summary>Whether it names no variable of a run to a tool that is told no names (<see cref="Requests.RunReply.NamesNothing"/>); an older one prints each, so it is given no whole environment for such a tool.</summary>
    public bool HidesNames { get; init; } = true;
}

/// <summary>The session a connection is now attached to, or why it is not attached.</summary>
/// <param name="Session">The session's identifier, or null when the connection was not attached.</param>
/// <param name="Refusal">Why not, for the audit line, or null when it was attached.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record AttachReply(string? Session, AuditMethod? Refusal, string Reason)
{
    /// <summary>Whether the connection may now make requests.</summary>
    public bool Attached => Session is { Length: > 0 } && Refusal is null;

    /// <summary>The answering keypaste's version, or null from one older than this field; display only, for <c>keypaste doctor</c>.</summary>
    public string? OwnerVersion { get; init; }

    /// <summary>
    /// The terminal edits the owner takes, by their wire words, such as <c>share-add</c>; null from an owner older than this field,
    /// which takes none of the edits added with it. A terminal asks this rather than inferring from a version number.
    /// </summary>
    public IReadOnlyList<string>? Edits { get; init; }

    /// <summary>
    /// For a browser's attachment, the database hash the extension files this vault's pairing under, in lowercase hex; null for
    /// any other attachment, a refusal, or an owner that pairs no browsers.
    /// </summary>
    public string? DatabaseHash { get; init; }

    /// <summary>
    /// For a browser's attachment, what this owner decides beyond keypaste 1.0.0, from <see cref="BrowserFeatures"/>, so a relay
    /// forwards only those; null for any other attachment, a refusal, or an owner older than this field.
    /// </summary>
    public IReadOnlyList<string>? BrowserFeatures { get; init; }

    /// <summary>Whether this owner answers a bridge that asks again before its agent gets a value (<see cref="Requests.HandOverRequest"/>); false from an older one, whose values a bridge does not ask for.</summary>
    public bool HandsOver { get; init; }

    /// <summary>Whether it answers that about a set and a run too; false from an older one, which a bridge asks for neither.</summary>
    public bool HandsOverAll { get; init; }

    /// <summary>For a refusal because the two speak different versions, which side is the older one; otherwise null.</summary>
    public OlderSide? Older { get; init; }

    /// <summary>A connection attached to a session.</summary>
    /// <param name="session">The session's identifier.</param>
    /// <returns>The reply.</returns>
    public static AttachReply To(string session) => new(session, null, string.Empty);

    /// <summary>A connection that was not attached.</summary>
    /// <param name="method">vault-locked or no-session.</param>
    /// <param name="reason">keypaste's own words.</param>
    /// <returns>The reply.</returns>
    public static AttachReply Refused(AuditMethod method, string reason) => new(null, method, reason);
}

/// <summary>Asks the owner to lock now.</summary>
public sealed record LockRequest
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Whether the owner has locked.</summary>
/// <param name="Locked">Whether the session the request was made under has ended.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record LockReply(bool Locked, string Reason);

/// <summary>A terminal's receipt for the share link a reply on this connection handed it, by the link's id.</summary>
/// <param name="Id">The link's id.</param>
public sealed record ShareReceivedRequest(string Id)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Whether the owner took a terminal's receipt for a link it was waiting on.</summary>
/// <param name="Taken">Whether a link handed over on this connection was waiting for it.</param>
public sealed record ShareReceivedReply(bool Taken);
