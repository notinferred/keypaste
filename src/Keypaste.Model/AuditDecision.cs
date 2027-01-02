namespace Keypaste.Model;

/// <summary>The authorization answer a bridge gave.</summary>
public enum AuditDecision
{
    /// <summary>Nothing was released.</summary>
    Denied = 0,

    /// <summary>The request was allowed.</summary>
    Granted = 1,
}

/// <summary>How a decision was reached.</summary>
/// <remarks>
/// An agent reads a refusal and decides whether to try again: <see cref="OutOfScope"/> means never,
/// <see cref="Prompt"/> with <see cref="AuditDecision.Denied"/> means a person said no, and only
/// <see cref="Busy"/> and <see cref="TimedOut"/> mean nobody got to it.
/// Only <see cref="Exposure"/>, <see cref="Prompt"/>, <see cref="Allowed"/>, <see cref="AlwaysAllowed"/>, <see cref="UntilLocked"/>, <see cref="UntilLockedEnded"/>, <see cref="Automatic"/>,
/// <see cref="Token"/>, <see cref="Narrowing"/>, <see cref="RulesChanged"/>, <see cref="Merged"/>, <see cref="Removed"/>, <see cref="Picked"/>, <see cref="Answered"/>, <see cref="LookedUp"/>, <see cref="Continued"/>, <see cref="MasterPassword"/> and, for a command that failed to give what it logged, <see cref="Failed"/> ever accompany <see cref="AuditDecision.Granted"/>.
/// <see cref="Allowed"/>, <see cref="Automatic"/>, <see cref="AlwaysAllowed"/> and <see cref="UntilLocked"/> are the releases no person saw, so they must
/// never be logged as <see cref="Prompt"/>, which claims a person acted on this request.
/// Adding a member means adding a case to <c>AuditLog.Wire</c>.
/// </remarks>
public enum AuditMethod
{
    /// <summary>The vault could not be opened, so there was nothing to answer with.</summary>
    VaultLocked = 0,

    /// <summary>No approval path existed. Written before keypaste could ask a person, when every request was denied; kept because the log is
    /// append-only and old lines still mean what they meant when written.</summary>
    NotImplemented = 1,

    /// <summary>The entry named lies outside what this server was told it may expose.</summary>
    OutOfScope = 2,

    /// <summary>The arguments did not satisfy the tool's schema.</summary>
    InvalidRequest = 3,

    /// <summary>Allowed because everything named lay inside the configured exposure. Listing names
    /// only; releasing a credential always needs a person or a mode the person set.</summary>
    Exposure = 4,

    /// <summary>A person was shown this specific request and answered it (docs/security-model.md law 2).</summary>
    Prompt = 5,

    /// <summary>Released without asking by an Always allow row a person chose, never a person's
    /// approval of this request. It records the reason given for <em>this</em> request, the one nobody read.</summary>
    AlwaysAllowed = 6,

    /// <summary>Nobody answered inside the window. Silence is a denial.</summary>
    TimedOut = 7,

    /// <summary>The client gave up on the request, or went away, before anyone answered.</summary>
    Cancelled = 8,

    /// <summary>No approver was reachable, so there was nobody to ask.</summary>
    NoApprover = 9,

    /// <summary>Another request was in front of a person and this one could not wait its turn.</summary>
    Busy = 10,

    /// <summary>The same request was refused a moment ago and has not served its cooldown.</summary>
    Cooldown = 11,

    /// <summary>Asking, resolving or reading went wrong. Fail closed (docs/security-model.md law 7).</summary>
    Failed = 12,

    /// <summary>A tool was called before the <c>initialize</c> handshake completed, so nothing is
    /// known about who is calling.</summary>
    /// <remarks>
    /// A client that ignores the protocol still gets its request read. Answering would put it to a
    /// person, or release it under the caller's mode, with the caller missing from both the dialog and the log —
    /// the one field the human judges by.
    /// </remarks>
    NotInitialized = 15,

    /// <summary>The request was authorized and the reply carrying the field would not fit one
    /// message, so nothing was returned.</summary>
    /// <remarks>
    /// A word of its own rather than a reuse: <see cref="Failed"/> says asking went wrong and here it
    /// went right, while <see cref="Prompt"/> beside <see cref="AuditDecision.Denied"/> already means
    /// a person said no. The reason names which authority the release had, so an Automatic release is
    /// never written up as a human act. Like <see cref="Unfillable"/>, a denial that always follows an authorization.
    /// </remarks>
    Undeliverable = 16,

    /// <summary>The request did not come from a connection attached to the session now holding the
    /// vault it named, so it was not considered.</summary>
    /// <remarks>
    /// Distinct from <see cref="VaultLocked"/>: the vault may be unlocked, but not in the session
    /// this request belonged to, or not by the process it reached.
    /// </remarks>
    NoSession = 17,

    /// <summary>The vault's owner holds a copy that no longer matches its file, so it answered
    /// nothing from it.</summary>
    /// <remarks>
    /// Somebody else wrote the file, which lasts until a person reloads it, or a change made in the
    /// owner has not been saved yet, or a reload or a merge replaced the copy a request was waiting on, which
    /// withdrew it. The reason says which.
    /// </remarks>
    VaultChanged = 18,

    /// <summary>Released or refused under a scoped token rather than a prompt or a mode. Written by 1.0.0, whose tokens 1.0.1 removed; kept
    /// because the log is append-only and old lines still mean what they meant when written.</summary>
    Token = 19,

    /// <summary>A share link was created.</summary>
    ShareCreated = 20,

    /// <summary>A share link was revoked.</summary>
    ShareRevoked = 21,

    /// <summary>The agent's settings give it no values, so a request for one was refused before anything was resolved.</summary>
    InjectOnly = 22,

    /// <summary>Released without asking because the agent's mode for the entry is Automatic, a setting the person confirmed.</summary>
    /// <remarks>Nobody was shown this request, so it is never written as <see cref="Prompt"/>.</remarks>
    Automatic = 23,

    /// <summary>The agent's settings do not let it run commands, so a run was refused before anything was resolved.</summary>
    RunOff = 24,

    /// <summary>A change to an agent's settings, or to an item's kind, that gives agents nothing more, applied at once without asking.</summary>
    Narrowing = 25,

    /// <summary>A terminal's edit that changed nothing, as the vault already held it or could not make it, which the person let the terminal be told; before 1.1.0, one the vault already held, answered unasked.</summary>
    Unchanged = 26,

    /// <summary>The request was authorized and the value asked for holds a KeePass placeholder keypaste does not fill in, so nothing was released.</summary>
    /// <remarks>
    /// Not <see cref="Failed"/>: nothing went wrong, and asking again ends the same way until a person edits the
    /// item, so the field cools down as a refusal's does. The reason names the placeholder, never a value.
    /// </remarks>
    Unfillable = 27,

    /// <summary>The vault's holder merged another program's save with the changes its copy held and saved the result.</summary>
    /// <remarks>Released nothing and was asked of nobody: the line names the items the merge decided between, never a value.</remarks>
    Merged = 28,

    /// <summary>A browser asked to pair while the person had not armed pairing, so it was refused before anybody was asked.</summary>
    NotArmed = 29,

    /// <summary>A browser presented a pairing the vault does not hold for its build and key, so its check was refused.</summary>
    NotPaired = 30,

    /// <summary>The person removed a browser's pairing, which released nothing and took its access away.</summary>
    Removed = 31,

    /// <summary>Released, or a command started, without asking because the agent's mode is Automatic with commands, a setting the person confirmed.</summary>
    /// <remarks>Nobody was shown this request, so it is never written as <see cref="Prompt"/>; keypaste approved nothing about what the command does (T-35).</remarks>
    AutomaticCommands = 32,

    /// <summary>
    /// Released without asking because the field's category is Allow for every agent: a URL, a username shown, or a rule the person
    /// confirmed; or an item's needs-update tag added or removed, which an agent may do without asking.
    /// </summary>
    /// <remarks>Nobody was shown this request, so it is never written as <see cref="Prompt"/>.</remarks>
    Allowed = 33,

    /// <summary>Refused without asking because the field's category is Blocked for agents, as a passkey's always is.</summary>
    Blocked = 34,

    /// <summary>This computer's agent rules changed where it was asked, as <c>keypaste agents</c> does, with nobody shown a confirmation.</summary>
    /// <remarks>Released nothing; any program the person runs can run that verb, so the line never claims a person acted.</remarks>
    RulesChanged = 35,

    /// <summary>The vault's owner signed the chain up to this line with the vault's checkpoint key.</summary>
    /// <remarks>Released nothing and was asked of nobody; <c>keypaste log</c> and Activity do not list it.</remarks>
    Checkpoint = 36,

    /// <summary>One agent's or one browser pairing's lookups of one UTC day, folded into one line by the vault's owner once they were 30 days old.</summary>
    Folded = 37,

    /// <summary>Whole UTC days older than the period the person keeps the log for, removed by the vault's owner.</summary>
    Expired = 38,

    /// <summary>The vault's owner sealed the log it compacted with the vault's checkpoint key.</summary>
    /// <remarks>Released nothing and was asked of nobody; <c>keypaste log</c> and Activity do not list it.</remarks>
    Compaction = 39,

    /// <summary>A login filled in a paired browser because the person picked it in keypaste's list in the page.</summary>
    /// <remarks>The pick is the extension's word, which keypaste cannot check (THREATS.md T-59), so it is never written as <see cref="Prompt"/>.</remarks>
    Picked = 40,

    /// <summary>A project's run started because the person pressed Run, or Run again, in keypaste's own window or menu, which no other program can press.</summary>
    /// <remarks>Nobody was shown a card about this run, so it is never written as <see cref="Prompt"/>.</remarks>
    Pressed = 41,

    /// <summary>A project's stage loaded into an interactive shell again, unasked, under the person's Allow in this terminal for that shell earlier in the same unlock.</summary>
    /// <remarks>Nobody was shown this load, so it is never written as <see cref="Prompt"/>; a set whose names, items or protection changed is asked again.</remarks>
    ShellGrant = 42,

    /// <summary>A protected stage's set, which a shell never loads by itself, refused before anybody was asked.</summary>
    Protected = 43,

    /// <summary>A shell's load whose asker the system did not show as keypaste started by that interactive shell, refused before anybody was asked.</summary>
    Unbound = 44,

    /// <summary>A terminal was told unasked whether an item it named exists, by 1.0.1 or 1.0.2; read in old lines, written no more.</summary>
    LookedUp = 45,

    /// <summary>A browser's password generated, or a login saved, updated, drafted, discarded or undone, on the person's click or answer in keypaste's bar in the page.</summary>
    /// <remarks>The click and the answer are the extension's word, which keypaste cannot check (THREATS.md T-59, T-68), so it is never written as <see cref="Prompt"/>.</remarks>
    Answered = 46,

    /// <summary>Released without asking under an Always allow the person gave in this unlock, which lasts until the vault locks.</summary>
    /// <remarks>Nobody was shown this request, so it is never written as <see cref="Prompt"/>.</remarks>
    UntilLocked = 47,

    /// <summary>An Always allow that lasted until the vault locks ended: at the lock, as keypaste quit, at a rule change for its agent, or when the person forgot it.</summary>
    /// <remarks>Released nothing and was asked of nobody; the line names the agent, the item and the field, never a value.</remarks>
    UntilLockedEnded = 48,

    /// <summary>A request for a value the person denied earlier in this unlock, for the same requester, refused without asking until the vault locks.</summary>
    /// <remarks>Nobody was shown it; the line names the requester, the place and the name, never a value.</remarks>
    NameDenied = 49,

    /// <summary>
    /// A part of a login filled in a paired browser with no pick of its own, because it continued, within two minutes on the same
    /// site, a fill the person picked: the password after the username, or the one-time code.
    /// </summary>
    /// <remarks>The continuation is the extension's word, as the pick was, so it is never written as <see cref="Prompt"/>.</remarks>
    Continued = 50,

    /// <summary>A project folder's <c>.env</c> written, removed, turned on or off, or taken into the vault, under the choice the person made in the app for that folder.</summary>
    /// <remarks>keypaste writes the file again by itself after each change, with nobody shown it, so it is never written as <see cref="Prompt"/>.</remarks>
    EnvFile = 51,

    /// <summary>A request from an agent that the vault can't say was connected in it, since the vault's agent rules aren't used.</summary>
    NotConnected = 52,

    /// <summary>A new login saved from a browser with no answer of the person's, once the page showed that it worked.</summary>
    /// <remarks>That the person sent it is the extension's word (THREATS.md T-68).</remarks>
    SavedUnasked = 53,

    /// <summary>A command may give a value out of a vault it opened itself with the master password it was given, asking nobody.</summary>
    MasterPassword = 54,

    /// <summary>A repeat of a request the person allowed and that was already answered, which gave it nothing and asked nobody.</summary>
    Repeated = 55,
}
