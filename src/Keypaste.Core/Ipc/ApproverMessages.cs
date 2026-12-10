using Keypaste.Core.Audit;
using Keypaste.Core.Editing;

namespace Keypaste.Core.Ipc;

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

    /// <summary>The reply carrying a project's env set; no request has this kind.</summary>
    Env = 4,

    /// <summary>Asks the owner to lock now.</summary>
    Lock = 7,
    /// <summary>A request for one profile of a project's env set, or a subset of its keys, for <c>keypaste run --session</c>, subject to a human saying yes.</summary>
    EnvProfile = 8,
    /// <summary>1.0.0's <c>keypaste run --token</c>, which 1.0.1 removed: answered only with a refusal saying so, its token never read.</summary>
    TokenEnv = 9,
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

    /// <summary>A shell hook's request to load a project's stage into the interactive shell it runs in, answered with an env reply.</summary>
    ShellLoad = 26,

    /// <summary>A shell hook's question whether its shell's grant still stands, which releases nothing and is not recorded.</summary>
    ShellAlive = 27,

    /// <summary>A terminal's question whether an item it names exists, answered without asking anybody and recorded.</summary>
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

    /// <summary>
    /// The KeePassXC-Browser build a browser relay attaches for, as its browser named the caller, which makes this a browser's
    /// attachment; null from a bridge, a runner or a terminal.
    /// </summary>
    /// <remarks>Whoever can reach the pipe can name it, as anything can start the relay with it (THREATS.md T-48).</remarks>
    public string? Browser { get; init; }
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
    /// For a browser's attachment, what this owner decides beyond keypaste 1.0.0, from <see cref="Ipc.BrowserFeatures"/>, so a relay
    /// forwards only those; null for any other attachment, a refusal, or an owner older than this field.
    /// </summary>
    public IReadOnlyList<string>? BrowserFeatures { get; init; }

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

/// <summary>What a change to this computer's agent rules does to one agent, or to Every agent.</summary>
public enum RulesChangeKind
{
    /// <summary>Lets it ask to run commands, each run still asked.</summary>
    RunOn = 0,

    /// <summary>Stops it running commands.</summary>
    RunOff = 1,

    /// <summary>Forgets it, which turns its run off.</summary>
    Remove = 2,

    /// <summary>Sets its own rule for one category to Ask, Block or what Settings sets, never to more without asking; the target is <c>category=rule</c>.</summary>
    Set = 3,

    /// <summary>Forgets one of its Always allow answers or picks; the target is the answer's key.</summary>
    Forget = 4,

    /// <summary>Lets every agent without a run switch of its own ask to run commands, once the person at the owner confirms it; names no agent.</summary>
    EveryRunOn = 5,

    /// <summary>Stops every agent without a run switch of its own running commands; names no agent.</summary>
    EveryRunOff = 6,
}

/// <summary>Asks the owner to change one agent, or Every agent, in this computer's rules, which only the owner can seal.</summary>
/// <param name="Agent">The agent's name, its bridge's <c>--client-label</c>; empty for a change to Every agent.</param>
/// <param name="Change">What changes.</param>
public sealed record RulesChangeRequest(string Agent, RulesChangeKind Change)
{
    /// <summary>What a <see cref="RulesChangeKind.Set"/> or <see cref="RulesChangeKind.Forget"/> names, otherwise empty.</summary>
    public string Target { get; init; } = string.Empty;

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Whether the change is to Every agent, naming no agent.</summary>
    public bool IsEveryAgent => Change is RulesChangeKind.EveryRunOn or RulesChangeKind.EveryRunOff;
}

/// <summary>What became of a change to this computer's agent rules.</summary>
/// <param name="Changed">Whether the rules now hold it, sealed.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record RulesChangeReply(bool Changed, string Reason)
{
    /// <summary>Whether the owner recorded the change in its log.</summary>
    public bool Recorded { get; init; }

    /// <summary>A refusal's code, as its audit line records it, so a terminal tells a person's Deny from a failure; null when none was sent.</summary>
    public AuditMethod? Refusal { get; init; }
}

/// <summary>
/// Asks the owner to make a terminal's edit to its vault's items, which it checks again itself, puts
/// to the person and saves under its claim.
/// </summary>
/// <param name="Edit">The edit, carrying the new values it writes and never a master password.</param>
/// <remarks><see cref="ToString"/> names the verb only, so no interpolated request can print a value.</remarks>
public sealed record EditRequest(TerminalEdit Edit)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>
    /// The folder holding the <c>.env.keypaste</c> whose bytes <see cref="SealedFile"/> carries, when the folder's file chooses the
    /// project of a project verb's edit, which then names none; null otherwise.
    /// </summary>
    public string? Folder { get; init; }

    /// <summary>The folder's <c>.env.keypaste</c> exactly as read, which the owner verifies and takes the edit's project from; null otherwise.</summary>
    public byte[]? SealedFile { get; init; }

    /// <inheritdoc/>
    public override string ToString() => $"edit: {Edit}";
}

/// <summary>What became of a terminal's edit.</summary>
/// <param name="Decision">Whether it was made.</param>
/// <param name="Method">How it was decided: <see cref="AuditMethod.Prompt"/> for the person's answer, <see cref="AuditMethod.Unchanged"/> when nothing needed writing, or a refusal's method.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record EditReply(AuditDecision Decision, AuditMethod Method, string Reason)
{
    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }

    /// <summary>Why the edit could not be made as asked, when the vault refused it rather than a person or the session.</summary>
    public EditRefusalKind? Refusal { get; init; }

    /// <summary>What was changed, or what the vault already held; null when nothing was decided.</summary>
    public EditDone? Done { get; init; }
}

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

/// <summary>
/// One part of the file a terminal's <c>set --attach</c> writes, sent ahead of its edit on the same connection because the
/// file may be larger than one frame.
/// </summary>
/// <param name="Total">The whole file's length in bytes, the same in every part.</param>
/// <param name="Offset">Where this part starts, which is how many bytes the parts before it held.</param>
/// <param name="Data">This part's bytes, at most <see cref="ApproverWire.MaximumAttachmentPartBytes"/>.</param>
/// <remarks><see cref="ToString"/> names the offset and length only, so no interpolated request prints the file.</remarks>
public sealed record AttachmentPartRequest(int Total, int Offset, byte[] Data)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <inheritdoc/>
    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"attachment part: {Data.Length} bytes at {Offset} of {Total}");
}

/// <summary>Whether the owner holds a part of a terminal's file, and how much of the file it holds so far.</summary>
/// <param name="Accepted">Whether the part was taken.</param>
/// <param name="Received">How many of the file's bytes the owner holds for this connection; none once a part is refused.</param>
/// <param name="Reason">keypaste's own words; empty for a part taken.</param>
public sealed record AttachmentPartReply(bool Accepted, int Received, string Reason)
{
    /// <summary>Why the file can't be written as sent, as an edit naming it would be refused; null otherwise.</summary>
    public EditRefusalKind? Refusal { get; init; }
}

/// <summary>Asks the owner whether the vault holds an item at the path a terminal names, so <c>keypaste set</c> knows to ask for a new item's password.</summary>
/// <param name="Name">The item's group and title, as the terminal typed them.</param>
public sealed record ItemExistsRequest(EntryName Name)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Whether the item a terminal named exists, or why the owner would not say.</summary>
/// <param name="Exists">Whether it exists; null when the owner refused to answer.</param>
/// <param name="Method"><see cref="AuditMethod.LookedUp"/> for an answer, or a refusal's method.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record ItemExistsReply(bool? Exists, AuditMethod Method, string Reason)
{
    /// <summary>Whether the owner recorded the lookup in its audit log before replying.</summary>
    public bool Recorded { get; init; }

    /// <summary>Why the vault could not answer for the name, as an edit naming it would be refused; null otherwise.</summary>
    public EditRefusalKind? Refusal { get; init; }
}
