using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Mcp.Tools;

namespace Keypaste.Mcp;

/// <summary>Whether the vault could be read at all, and if not, how the asking ended.</summary>
internal enum VaultAvailability
{
    /// <summary>
    /// An approver answered and had no vault open. <see cref="ToolText.VaultLocked"/> is what the
    /// agent is told.
    /// </summary>
    Locked = 0,

    /// <summary>The names were read.</summary>
    Available = 1,

    /// <summary>An owner was reached and the exchange failed, or the source threw.</summary>
    Failed = 2,

    /// <summary>
    /// Every connection the bridge may open to the approver was carrying an exchange, so this listing was
    /// refused rather than queued. <see cref="ToolText.Busy"/> is what the agent is told.
    /// </summary>
    Busy = 3,

    /// <summary>
    /// No session holding this bridge's vault would take the listing: none was named, or the process
    /// that answered holds another vault.
    /// </summary>
    NoSession = 4,

    /// <summary>
    /// The owner's copy of the vault no longer matches its file, so it named nothing.
    /// <see cref="ToolText.VaultChanged"/> is what the agent is told.
    /// </summary>
    Changed = 5,

    /// <summary>
    /// The owner answered without recording the listing, so nothing it named is shown.
    /// <see cref="ToolText.AuditUnavailable"/> is what the agent is told.
    /// </summary>
    Unrecorded = 6,

    /// <summary>The agent withdrew the call before an answer it could read.</summary>
    Cancelled = 7,

    /// <summary>No process holding the vault could be reached.</summary>
    NoApprover = 8,

    /// <summary>This agent isn't connected in the vault, or its owner can't say it was. <see cref="ToolText.NotConnected"/> is what the agent is told.</summary>
    NotConnected = 9,
}

/// <summary>What the vault had to say when asked for its entry names or searched.</summary>
/// <param name="Availability">Whether there was anything to say.</param>
/// <param name="Names">The entries a listing named with their field names and project tags, unsanitized and unfiltered. Empty unless available.</param>
/// <param name="Reason">A human-readable explanation, used when the answer is a refusal.</param>
/// <param name="Complete">Whether these are all the names there were.</param>
/// <remarks>
/// <paramref name="Complete"/> is what the approver said, carried rather than recomputed. The
/// bridge cannot work it out for itself: it sees only the names that survived one frame, so a
/// listing cut short upstream and a listing that was always this size look identical from here.
/// </remarks>
internal sealed record EntryNameListing(
    VaultAvailability Availability,
    IReadOnlyList<ListedEntry> Names,
    string Reason,
    bool Complete)
{
    /// <summary>The items a search found with their links, unsanitized and unfiltered, best first. Empty unless available.</summary>
    public IReadOnlyList<FoundAccess> Found { get; init; } = [];

    /// <summary>How many items matched the search in all, those an earlier page gave included.</summary>
    public int Matched { get; init; }

    /// <summary>How many of those come before <see cref="Found"/>.</summary>
    public int Passed { get; init; }

    /// <summary>The unlocked session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>The ID the owner recorded the search under, by which it is told what the answer names; null when it was not asked for.</summary>
    public string? Request { get; init; }

    /// <summary>Whether the owner recorded this listing, so the bridge writes no line.</summary>
    public bool Recorded { get; init; }

    /// <summary>The app is still recording a refusal. No names can be shown.</summary>
    public bool Recording { get; init; }

    /// <summary>Whether the keypaste app listens locked on this vault and the listing has not yet waited there, so it may.</summary>
    public bool LockedInApp { get; init; }

    /// <summary>The reason the bridge's line records when it differs from what the agent is told, or null when it does not.</summary>
    public string? AuditReason { get; init; }

    /// <summary>How the bridge's line records a listing or search that showed nothing.</summary>
    /// <exception cref="InvalidOperationException">The vault was read.</exception>
    public AuditMethod RefusalMethod => Availability switch
    {
        VaultAvailability.Locked => AuditMethod.VaultLocked,
        VaultAvailability.Busy => AuditMethod.Busy,
        VaultAvailability.NoSession => AuditMethod.NoSession,
        VaultAvailability.Changed => AuditMethod.VaultChanged,
        VaultAvailability.NotConnected => AuditMethod.NotConnected,
        VaultAvailability.Cancelled => AuditMethod.Cancelled,
        VaultAvailability.NoApprover => AuditMethod.NoApprover,
        VaultAvailability.Failed or VaultAvailability.Unrecorded => AuditMethod.Failed,
        _ => throw new InvalidOperationException("a vault that was read refused nothing"),
    };
}

/// <summary>
/// The seam between the bridge and an unlocked vault.
/// </summary>
/// <remarks>
/// <para>
/// It yields <see cref="ListedEntry"/>, whose every member is a name, and for a search <see cref="IndexedEntry"/>, which
/// adds only its kind, its web origin and, when Settings shows it, its username. So no implementation — including the one that
/// reads a real unlocked vault — can return a password through the listing or search path even by mistake. That is a structural guarantee, not a promise (THREATS.md T-8).
/// </para>
/// <para>
/// <b><c>ask</c> deliberately does not use this.</b> It is served by a separate seam
/// for approval and retrieval. Fusing the two into one "vault access" abstraction would hand the
/// listing path the ability to return a secret, which is the single change most likely to turn
/// <c>find</c> into an exfiltration tool.
/// </para>
/// </remarks>
internal interface IEntryNameSource
{
    /// <summary>Reads every entry name the vault holds.</summary>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>The names, or a refusal.</returns>
    /// <param name="locates">Whether the names only find which vault holds an item and none is shown to the agent.</param>
    ValueTask<EntryNameListing> ListAsync(CancellationToken cancellationToken, bool locates = false);

    /// <summary>Searches the items the vault may show.</summary>
    /// <param name="query">What to search for, already checked to be within its bounds.</param>
    /// <param name="limit">The most items to send.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <param name="confirms">Whether <see cref="ShownAsync"/> will say which of the items the answer names, because other vaults' items share it.</param>
    /// <returns>The items found, or a refusal.</returns>
    ValueTask<EntryNameListing> FindAsync(AccessQuery query, int limit, CancellationToken cancellationToken, bool confirms = false);

    /// <summary>Has the vault's owner record which of the items a search sent are in the answer the agent gets.</summary>
    /// <param name="request">The search's <see cref="EntryNameListing.Request"/>.</param>
    /// <param name="handles">The handle of each item the answer names.</param>
    /// <param name="cancellationToken">Cancelled when the answer is no longer wanted.</param>
    /// <returns>Whether it was recorded; the answer is given only then.</returns>
    ValueTask<bool> ShownAsync(string request, IReadOnlyList<string> handles, CancellationToken cancellationToken);
}

/// <summary>Asks the process holding the vault which names may be shown.</summary>
/// <remarks>
/// <para>
/// This is what closes THREATS.md T-7. The bridge cannot unlock anything — its stdin and stdout
/// <em>are</em> the protocol stream and Claude Desktop starts it with no terminal — so it asks the
/// process a person unlocked the vault in.
/// </para>
/// <para>
/// <b>Listing stays separate from release over the pipe.</b> What comes back over the wire is names
/// alone — each entry's group path, title, field names and tags, and for a search its kind, origin
/// and username — decoded into <see cref="ListedEntry"/> and <see cref="IndexedEntry"/>, types with
/// nowhere to put a secret. Sharing one pipe with the credential path does not fuse them; sharing
/// an interface would.
/// </para>
/// </remarks>
/// <param name="approver">The link to the vault's owner.</param>
/// <param name="options">What the bridge was started with.</param>
/// <param name="vault">The vault, whose locked app is told when nothing holds it, or null without one.</param>
/// <param name="waits">Whether a listing or search finding the vault locked in the app waits on its unlock screen, and one finding another program's save waits for its reload.</param>
internal sealed class ApproverEntryNameSource(ApproverConnection approver, ServerOptions options, BridgeVault? vault, bool waits = false)
    : IEntryNameSource
{
    /// <summary>This vault's names, asked so that a listing or search waits on its unlock screen or for its reload (S-0008b).</summary>
    internal IEntryNameSource Waiting() => new ApproverEntryNameSource(approver, options, vault, waits: true);

    /// <inheritdoc/>
    public async ValueTask<EntryNameListing> ListAsync(CancellationToken cancellationToken, bool locates = false)
    {
        var (reply, outcome, refusal) = await approver
            .ListAsync(new NamesRequest(options.Exposure.Globs) { ClientLabel = options.ClientLabel, Waits = waits, Locates = locates }, cancellationToken, waits)
            .ConfigureAwait(false);

        var answer = reply is null ? (Answer?)null : new Answer(reply.VaultUnlocked, reply.Refusal, reply.Session, reply.Recorded);

        return await RefusalAsync(answer, outcome, refusal, cancellationToken).ConfigureAwait(false)
            ?? new EntryNameListing(VaultAvailability.Available, reply!.Names, string.Empty, reply.Complete)
            {
                Session = reply.Session,
                Recorded = true,
            };
    }

    /// <inheritdoc/>
    public async ValueTask<EntryNameListing> FindAsync(AccessQuery query, int limit, CancellationToken cancellationToken, bool confirms = false)
    {
        ArgumentNullException.ThrowIfNull(query);

        var (reply, outcome, refusal) = await approver
            .FindAsync(
                new FindRequest(options.Exposure.Globs, query.Text, query.Host, query.Kind, query.RelatedTo)
                {
                    ClientLabel = options.ClientLabel,
                    Project = query.Project,
                    Skip = query.Skip,
                    After = query.After,
                    Limit = limit,
                    Waits = waits,
                    Confirms = confirms,
                },
                cancellationToken,
                waits)
            .ConfigureAwait(false);

        var answer = reply is null ? (Answer?)null : new Answer(reply.VaultUnlocked, reply.Refusal, reply.Session, reply.Recorded);

        return await RefusalAsync(answer, outcome, refusal, cancellationToken).ConfigureAwait(false)
            ?? new EntryNameListing(VaultAvailability.Available, [], string.Empty, reply!.Complete)
            {
                Found = reply.Found,
                Matched = reply.Matched,
                Passed = reply.Passed,
                Session = reply.Session,
                Request = reply.Request,
                Recorded = true,
            };
    }

    /// <inheritdoc/>
    public async ValueTask<bool> ShownAsync(string request, IReadOnlyList<string> handles, CancellationToken cancellationToken)
    {
        var (reply, _, _) = await approver.ShownAsync(new ShownRequest(request, handles), cancellationToken).ConfigureAwait(false);

        return reply is { Recorded: true };
    }

    /// <summary>Why a listing or a search shows nothing, or null when the owner recorded an answer from an unlocked vault.</summary>
    private async ValueTask<EntryNameListing?> RefusalAsync(
        Answer? reply,
        ApproverOutcome outcome,
        AttachReply? refusal,
        CancellationToken cancellationToken)
    {
        // With every lane busy the listing is refused rather than queued, as a credential request
        // is. The refusals below say they are complete
        // because each returns before anything is rendered: saying otherwise would attach "some names
        // are missing" to an answer that never claimed to have any.
        if (outcome == ApproverOutcome.Busy)
        {
            return new EntryNameListing(VaultAvailability.Busy, [], ToolText.Busy, true);
        }

        if (outcome == ApproverOutcome.NoVault)
        {
            return new EntryNameListing(VaultAvailability.NoSession, [], ToolText.NoVault, true);
        }

        if (reply is null && refusal is { Older: { } older })
        {
            return new EntryNameListing(VaultAvailability.Failed, [], ToolText.Older(older), true);
        }

        if (outcome == ApproverOutcome.Refused)
        {
            return refusal?.Refusal == AuditMethod.VaultLocked
                ? new EntryNameListing(VaultAvailability.Locked, [], ToolText.VaultLocked, true)
                : new EntryNameListing(VaultAvailability.NoSession, [], ToolText.NoSession, true);
        }

        if (outcome == ApproverOutcome.Recording)
        {
            return new EntryNameListing(VaultAvailability.Failed, [], ToolText.AuditPending, true) { Recording = true };
        }

        // A listing must withhold names when either the wait or the answer could not be recorded.
        var recorded = McpAudit.Confirmation(outcome, reply?.Recorded);
        if (recorded is false)
        {
            return new EntryNameListing(VaultAvailability.Unrecorded, [], ToolText.AuditUnavailable, true)
            {
                Session = reply?.Session,
            };
        }

        if (cancellationToken.IsCancellationRequested || approver.HasInputEnded)
        {
            return new EntryNameListing(VaultAvailability.Cancelled, [], ToolText.Cancelled, true) { Recorded = recorded is true };
        }

        if (reply is not { } answer)
        {
            if (outcome == ApproverOutcome.Failed)
            {
                return new EntryNameListing(VaultAvailability.Failed, [], ToolText.ApproverFailed, true);
            }

            if (outcome == ApproverOutcome.OutOfReach)
            {
                return new EntryNameListing(VaultAvailability.NoApprover, [], ToolText.AppOutOfReach, true);
            }

            // The app's line for the wait is this listing's one record (law 3).
            if (outcome == ApproverOutcome.StayedLocked)
            {
                return new EntryNameListing(VaultAvailability.NoApprover, [], ToolText.AppLocked, true) { Recorded = true, LockedInApp = true };
            }

            return outcome == ApproverOutcome.LockedFull || (vault is not null && ApproverEndpoint.MayListen(vault.LockedAppName))
                ? new EntryNameListing(VaultAvailability.NoApprover, [], ToolText.AppLocked, true) { AuditReason = ToolText.AppLockedReason, LockedInApp = !waits }
                : new EntryNameListing(VaultAvailability.NoApprover, [], ToolText.NoApprover, true);
        }

        if (answer.Refusal == AuditMethod.VaultChanged)
        {
            return new EntryNameListing(VaultAvailability.Changed, [], ToolText.VaultChanged, true)
            {
                Session = answer.Session,
                Recorded = true,
            };
        }

        if (answer.Refusal == AuditMethod.NotConnected)
        {
            return new EntryNameListing(VaultAvailability.NotConnected, [], ToolText.NotConnected, true) { Session = answer.Session, Recorded = true };
        }

        return answer.VaultUnlocked
            ? null
            : new EntryNameListing(VaultAvailability.Locked, [], ToolText.VaultLocked, true) { Recorded = true };
    }

    /// <summary>What a listing's or a search's reply says about itself.</summary>
    private readonly record struct Answer(bool VaultUnlocked, Core.Audit.AuditMethod? Refusal, string? Session, bool Recorded);
}
