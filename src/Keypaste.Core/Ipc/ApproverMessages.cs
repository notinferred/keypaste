using Keypaste.Core.Approval;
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

/// <summary>
/// A request for the entry names an agent may be shown. It carries nothing, deliberately.
/// </summary>
/// <remarks>
/// <c>list_entry_names</c> takes no arguments (THREATS.md T-4), so there is nothing agent-controlled
/// to forward and no parameter that could be coaxed into widening the listing. The exposure comes
/// from the bridge's own configuration, not from the call.
/// </remarks>
/// <param name="Exposure">The globs the bridge was configured with, applied again by the approver.</param>
public sealed record NamesRequest(IReadOnlyList<string> Exposure)
{
    /// <summary>The bridge's <c>--client-label</c>, raw, as <see cref="CredentialRequest.ClientLabel"/> is: what the agent can see follows its settings.</summary>
    public string? ClientLabel { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>The entries the approver is willing to have shown, or why there are none.</summary>
/// <param name="VaultUnlocked">Whether a vault was open at all.</param>
/// <param name="Names">The raw, unsanitized entries inside the exposure, each with the fields its reach covers and its project tags. Sanitizing is the bridge's job.</param>
/// <param name="Reason">Why the list is empty, when it is. keypaste's own words, not an agent's.</param>
/// <param name="Complete">Whether these are all the names there were.</param>
/// <remarks>
/// <para>
/// <b><paramref name="Complete"/> has no default, deliberately.</b> One reply fits one frame, so a
/// listing can be cut short by how long its names are, and a reply that leaves names out must say
/// so — an agent told nothing assumes it has the lot. A defaulted <c>true</c> would compile every
/// existing construction unchanged, which is precisely how a future path forgets to say otherwise.
/// </para>
/// <para>
/// Each layer may lower it and none may raise it: the encoder drops what will not fit and clears
/// this, and the bridge reports whatever it was told.
/// </para>
/// </remarks>
public sealed record NamesReply(
    bool VaultUnlocked,
    IReadOnlyList<ListedEntry> Names,
    string Reason,
    bool Complete)
{
    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>
    /// Why an unlocked vault named nothing, when the reason has a word of its own; null reads as the
    /// vault being locked, as before this existed.
    /// </summary>
    public AuditMethod? Refusal { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }
}

/// <summary>An agent's search of the items its bridge exposes.</summary>
/// <param name="Exposure">The globs the bridge was configured with, applied again by the approver.</param>
/// <param name="Text">Text to find, as the agent wrote it, or null.</param>
/// <param name="Host">A host or URL, as the agent wrote it, or null.</param>
/// <param name="Kind">The kind of item, or null for any.</param>
/// <param name="RelatedTo">An entry's handle the items found are linked to, as the agent wrote it, or null.</param>
public sealed record FindRequest(IReadOnlyList<string> Exposure, string? Text, string? Host, ItemKind? Kind, string? RelatedTo)
{
    /// <summary>The bridge's <c>--client-label</c>, raw, as <see cref="NamesRequest.ClientLabel"/> is.</summary>
    public string? ClientLabel { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A project the items found are members of, as the agent wrote it, or null.</summary>
    public string? Project { get; init; }

    /// <summary>What the agent searches for.</summary>
    public AccessQuery Query => new(Text, Host, Kind, RelatedTo, Project);
}

/// <summary>The items a search found inside the exposure, each with its links, or why there are none.</summary>
/// <param name="VaultUnlocked">Whether a vault was open and the search was made.</param>
/// <param name="Found">The raw, unsanitized items, best first, at most <see cref="AccessIndex.MaximumResults"/>. Sanitizing is the bridge's job.</param>
/// <param name="Reason">Why nothing was searched, when nothing was. keypaste's own words, not an agent's.</param>
/// <param name="Complete">Whether these are all the items that matched; as with <see cref="NamesReply.Complete"/>, it has no default.</param>
public sealed record FindReply(
    bool VaultUnlocked,
    IReadOnlyList<FoundAccess> Found,
    string Reason,
    bool Complete)
{
    /// <summary>The projects the items found are members of, raw, at most <see cref="AccessIndex.MaximumProjects"/>; empty when nothing was found.</summary>
    public IReadOnlyList<AccessProject> Projects { get; init; } = [];

    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>Why nothing was searched, when the reason has a word of its own; null reads as the vault being locked.</summary>
    public AuditMethod? Refusal { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }
}

/// <summary>An agent's credential request, forwarded to whoever can ask a human about it.</summary>
/// <remarks>
/// <b>The exposure travels with the request</b> rather than being configured on the approver, and
/// that is deliberate. The bridge can check a path-shaped entry against its globs before forwarding,
/// but it cannot check a handle, because resolving one needs the vault it does not have. So the
/// approver re-checks after it resolves, using the same globs — otherwise a handle would be a way
/// around the exposure rule (THREATS.md T-4). Sending them is not a weakening: whoever spawns the
/// bridge already chooses its argv, which THREATS.md assumption 2 says outright.
/// </remarks>
public sealed record CredentialRequest
{
    /// <summary>The <c>entry</c> argument exactly as the agent wrote it, handle or path.</summary>
    public required string Entry { get; init; }

    /// <summary>Which field, or <c>totp</c> for the item's current TOTP code, already checked against <see cref="Approval.CredentialFields.IsRequestable"/>.</summary>
    public required string Field { get; init; }

    /// <summary>The attachment's name when <see cref="Field"/> is <see cref="Approval.CredentialFields.Attachment"/>, otherwise null.</summary>
    public string? Attachment { get; init; }

    /// <summary>The agent's stated reason, verbatim and untrusted (THREATS.md T-2).</summary>
    public required string Reason { get; init; }

    /// <summary>The globs the bridge was configured with.</summary>
    public required IReadOnlyList<string> Exposure { get; init; }

    /// <summary>What the client called itself. Unauthenticated, so display and audit only (T-3).</summary>
    public string? ClientName { get; init; }

    /// <summary>What version the client claimed. Same caveat.</summary>
    public string? ClientVersion { get; init; }

    /// <summary>
    /// The name a human gave this bridge with <c>--client-label</c>, raw and exactly as written.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Unlike <see cref="ClientName"/> this cannot be chosen by whoever <em>connects</em> — whoever
    /// spawns the bridge chooses it — which is the entire reason an agent's settings are kept under
    /// this and nothing else (THREATS.md T-3). Null when the operator set none, and a null label gets
    /// the defaults, beneath the settings for every other agent, <c>*</c>.
    /// </para>
    /// <para>
    /// <b>Raw, not sanitized.</b> The operator writes <c>--client-label claude-code</c> in one file
    /// and the vault keeps <c>claude-code</c>'s settings under the same name, and those two strings
    /// have to compare as written. <c>EntryNameSanitizer</c> is lossy, and two distinct labels collapsing into one
    /// identical display string would be a widening. The audit line keeps using the sanitized form,
    /// because that one is for reading.
    /// </para>
    /// </remarks>
    public string? ClientLabel { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>The approver's answer, and — on exactly one path — the field value itself.</summary>
/// <remarks>
/// <para>
/// <b><see cref="ToString"/> is overridden, and that is not cosmetic.</b> A positional or default
/// record prints every member, so one interpolated string in a log line, an exception message or a
/// debugger-friendly trace would put a live credential somewhere it can never be taken back from.
/// The override is the only thing standing between that and a stray <c>$"{reply}"</c>.
/// </para>
/// <para>
/// <see cref="Value"/> is a <see cref="string"/> because it crossed a process boundary as bytes and
/// there is nowhere else for it to land. It cannot be zeroed. SECURITY.md says so rather than
/// implying otherwise.
/// </para>
/// </remarks>
public sealed record CredentialReply
{
    /// <summary>Whether anything was released.</summary>
    public required AuditDecision Decision { get; init; }

    /// <summary>How the decision was reached, as its audit line says.</summary>
    public required AuditMethod Method { get; init; }

    /// <summary>keypaste's own one-line explanation. Trusted text, unlike the agent's reason.</summary>
    public required string Reason { get; init; }

    /// <summary>The entry the request resolved to, sanitized, or null when it resolved to none.</summary>
    public string? Entry { get; init; }

    /// <summary>The UUID, as hex, of the one item the reply is about, which its audit line names; never on the wire.</summary>
    /// <remarks>Null when the request reached no single item, as a picker nobody picked from has not.</remarks>
    internal string? Item { get; init; }

    /// <summary>How many seconds a released TOTP code has left in its period; zero for any other field.</summary>
    public int CodeSeconds { get; init; }

    /// <summary>The released field value. Present only when <see cref="Decision"/> is granted.</summary>
    public string? Value { get; init; }

    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }

    /// <summary>Whether this answers a request for an attachment, whose reply may fill <see cref="ApproverProtocol.MaximumAttachmentReplyFrameBytes"/>; never sent.</summary>
    internal bool ForAttachment { get; init; }

    /// <summary>A description with the credential left out.</summary>
    /// <returns>The decision and method, and never the value.</returns>
    public override string ToString() =>
        $"CredentialReply {{ Decision = {Decision}, Method = {Method}, Value = {(Value is null ? "none" : "<redacted>")} }}";
}

/// <summary>
/// Asks the owner to release a project's env set to a runner, which starts the command with it.
/// </summary>
/// <remarks>
/// The command and directory are what the person is shown; the owner runs nothing. They are the
/// runner's claim, and a program running as the same user could claim one command and run another
/// (THREATS.md T-30).
/// </remarks>
/// <param name="Project">The project whose set is asked for.</param>
/// <param name="Command">The command the runner will start, one argument per item.</param>
/// <param name="Directory">The directory it will start in.</param>
public sealed record EnvRequest(string Project, IReadOnlyList<string> Command, string Directory)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>The profile asked for; the default profile travels as the original <c>env</c> kind.</summary>
    public string Profile { get; init; } = EnvProfileNames.Default;

    /// <summary>The keys the runner will inject, or null for the whole set.</summary>
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>
    /// Each of <see cref="Keys"/>' variable IDs in the same order, null for a key its file names without one; null from a runner
    /// that sends none, whose keys resolve by name alone.
    /// </summary>
    public IReadOnlyList<string?>? Ids { get; init; }

    /// <summary>What a reference file makes of the set, as the runner claims it: <c>NAME ← KEY</c> and literal <c>NAME=value</c> lines; null outside reference-file mode.</summary>
    public IReadOnlyList<string>? FileLines { get; init; }

    /// <summary>The launch pass the app's Run confirmation issued for exactly this request, or null to ask the person.</summary>
    public string? Launch { get; init; }

    /// <summary>The folder holding the <c>.env.keypaste</c> whose bytes <see cref="SealedFile"/> carries, which the person allows; null outside a folder's file.</summary>
    public string? Folder { get; init; }

    /// <summary>The folder's <c>.env.keypaste</c> exactly as read, which the owner verifies and resolves from; null outside a folder's file.</summary>
    public byte[]? SealedFile { get; init; }

    /// <summary>A description with the launch pass left out.</summary>
    /// <returns>The set asked for, never the pass.</returns>
    public override string ToString() =>
        $"EnvRequest {{ Project = {Project}, Profile = {Profile}, Launch = {(Launch is null ? "none" : "<redacted>")} }}";
}

/// <summary>The owner's answer to an <see cref="EnvRequest"/>: the whole set, or why none of it.</summary>
/// <param name="Set">The set, with its values only when its outcome is <see cref="EnvOutcome.Resolved"/>.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record EnvReply(EnvResolved Set, string Reason)
{
    /// <summary>A refusal's code, as its audit line records it, so a caller tells a busy approver or a cooldown from a person's Deny; null when none was sent.</summary>
    public AuditMethod? Refusal { get; init; }

    /// <summary>A description with every value left out.</summary>
    /// <returns>The outcome, and never a value.</returns>
    public override string ToString() => $"EnvReply {{ Outcome = {Set.Outcome}, Variables = {Set.Variables.Count} }}";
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
/// <param name="Data">This part's bytes, at most <see cref="ApproverProtocol.MaximumAttachmentPartBytes"/>.</param>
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

/// <summary>One variable of an agent's run named by a <c>kp://</c> reference, parsed once when it is made.</summary>
public sealed record RunReference
{
    /// <summary>Makes the variable and parses its reference.</summary>
    /// <param name="name">The variable name the command sees.</param>
    /// <param name="reference">The reference, as the agent wrote it.</param>
    public RunReference(string name, string reference)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Reference = reference ?? throw new ArgumentNullException(nameof(reference));
        Parsed = KpReferences.TryParse(reference, out var parsed, out _) ? parsed : null;
    }

    /// <summary>The variable name the command sees.</summary>
    public string Name { get; }

    /// <summary>The reference, as the agent wrote it: what is sent and shown.</summary>
    public string Reference { get; }

    /// <summary>What <see cref="Reference"/> names, or null when it is not a reference <see cref="KpReferences.TryParse"/> accepts.</summary>
    public KpReference? Parsed { get; }
}

/// <summary>
/// Asks the owner to release approved secrets for a command an agent's bridge will start with them in
/// its environment.
/// </summary>
/// <remarks>
/// The owner runs nothing. The program, command and directory are the bridge's claim, as a runner's
/// are (THREATS.md T-30): they are what the person is shown and what the bridge starts.
/// </remarks>
public sealed record RunRequest
{
    /// <summary>The program's absolute path, as the bridge resolved it and will start it.</summary>
    public required string Program { get; init; }

    /// <summary>The command as the agent named it: its first item named the program.</summary>
    public required IReadOnlyList<string> Command { get; init; }

    /// <summary>The directory, every link resolved.</summary>
    public required string Directory { get; init; }

    /// <summary>The env project whose set is asked for, or null in reference mode.</summary>
    public string? Project { get; init; }

    /// <summary>The project's profile.</summary>
    public string Profile { get; init; } = EnvProfileNames.Default;

    /// <summary>Only these keys of the set, or null for the whole set.</summary>
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>Each variable and its reference, or null in set mode.</summary>
    public IReadOnlyList<RunReference>? References { get; init; }

    /// <summary>The agent's stated reason, verbatim and untrusted (THREATS.md T-2).</summary>
    public required string Reason { get; init; }

    /// <summary>The globs the bridge was configured with.</summary>
    public required IReadOnlyList<string> Exposure { get; init; }

    /// <summary>What the client called itself. Unauthenticated.</summary>
    public string? ClientName { get; init; }

    /// <summary>What version the client claimed. Unauthenticated.</summary>
    public string? ClientVersion { get; init; }

    /// <summary>The bridge's <c>--client-label</c>, raw, as <see cref="CredentialRequest.ClientLabel"/> is.</summary>
    public string? ClientLabel { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>The owner's answer to a <see cref="RunRequest"/>: the variables, or why none.</summary>
/// <param name="Set">The variables, with values only when its outcome is <see cref="EnvOutcome.Resolved"/>.</param>
/// <param name="Method">How it was decided, as its audit line says.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record RunReply(EnvResolved Set, AuditMethod Method, string Reason)
{
    /// <summary>Each entry released or asked about, as <see cref="ApprovalPrompt.Shown"/> writes it.</summary>
    public IReadOnlyList<string> Entries { get; init; } = [];

    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }

    /// <summary>A description with every value left out.</summary>
    /// <returns>The outcome and method, never a value.</returns>
    public override string ToString() =>
        $"RunReply {{ Outcome = {Set.Outcome}, Method = {Method}, Variables = {Set.Variables.Count} }}";
}
