using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>Where a vault's owner records each request it answers, before the reply leaves.</summary>
/// <remarks>
/// The owner writes these lines itself: whoever asked is the untrusted side, which could skip them or
/// point them elsewhere (THREATS.md T-14, T-30, T-32). A release whose line cannot be written is refused
/// and nothing in it is sent, and a listing that names anything is a release here (T-6). A refusal is
/// answered whether its line was written or not, since it releases nothing, and its reply says which.
/// A line written while answering a connection names the program on it (<see cref="PipeCaller"/>) and the request it answers (<see cref="AuditRequest"/>).
/// </remarks>
/// <param name="audit">Opens the owner's log, asked before each request is decided and again when it is answered; a null answer refuses the request.</param>
/// <param name="vault">The open vault, whose IDs a line gives the project it names; null for an owner whose lines name none.</param>
internal sealed class RequestRecorder(Func<AuditLog?> audit, Func<Vault?>? vault = null)
{
    /// <summary>Why a request is refused, before anybody is asked, while the owner's log will not open.</summary>
    internal const string Unopened = "the audit log could not be opened";

    private const string _unrecorded = "the audit log could not be written";

    /// <summary>Whether the log opens, checked before anybody is asked, so nobody answers a request this owner cannot record (T-6).</summary>
    internal bool Opens
    {
        get
        {
            try
            {
                return audit() is not null;
            }
            catch (ObjectDisposedException)
            {
                // The owner closed its log as the session ended.
                return false;
            }
        }
    }

    /// <summary>A listing once its line is written; one naming anything whose line cannot be written names nothing.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="record">Its line.</param>
    /// <returns>The reply to send, saying whether it was recorded.</returns>
    internal NamesReply Recorded(NamesReply reply, AuditRecord record) =>
        TryAppend(record) ? reply with { Recorded = true }
        : reply.Names.Count == 0 ? reply with { Recorded = false }
        : new NamesReply(false, [], _unrecorded, true) { Session = reply.Session, Refusal = AuditMethod.Failed };

    /// <summary>A search once its line is written; one naming anything whose line cannot be written names nothing.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="record">Its line.</param>
    /// <returns>The reply to send, saying whether it was recorded.</returns>
    internal FindReply Recorded(FindReply reply, AuditRecord record) =>
        TryAppend(record) ? reply with { Recorded = true }
        : reply.Found.Count == 0 ? reply with { Recorded = false }
        : new FindReply(false, [], _unrecorded, true) { Session = reply.Session, Refusal = AuditMethod.Failed };

    /// <summary>A credential reply once its line is written; a release whose line cannot be written becomes a refusal.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="record">Its line.</param>
    /// <returns>The reply to send, saying whether it was recorded.</returns>
    internal CredentialReply Recorded(CredentialReply reply, AuditRecord record) =>
        TryAppend(record) ? reply with { Recorded = true }
        : reply.Decision != AuditDecision.Granted ? reply with { Recorded = false }
        : new CredentialReply
        {
            Decision = AuditDecision.Denied,
            Method = AuditMethod.Failed,
            Reason = _unrecorded,
            Entry = reply.Entry,
            Session = reply.Session,
        };

    /// <summary>A linked set's reply once all its lines are written together; a set any of whose lines cannot be written is refused whole.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="records">One line per field released, or the one line of a refusal.</param>
    /// <returns>The reply to send, saying whether it was recorded.</returns>
    internal SetReply Recorded(SetReply reply, IReadOnlyList<AuditRecord> records) =>
        TryAppendAll(records) ? reply with { Recorded = true }
        : reply.Decision != AuditDecision.Granted ? reply with { Recorded = false }
        : new SetReply
        {
            Decision = AuditDecision.Denied,
            Method = AuditMethod.Failed,
            Reason = _unrecorded,
            Entries = reply.Entries,
            Session = reply.Session,
        };

    /// <summary>An agent's run reply once its line is written; a release whose line cannot be written becomes a refusal.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="record">Its line.</param>
    /// <returns>The reply to send, saying whether it was recorded.</returns>
    internal RunReply Recorded(RunReply reply, AuditRecord record) =>
        TryAppend(record) ? reply with { Recorded = true }
        : reply.Set.Outcome != EnvOutcome.Resolved ? reply with { Recorded = false }
        : new RunReply(EnvResolved.Refused(reply.Set.Project, EnvOutcome.Unreadable, profile: reply.Set.Profile), AuditMethod.Failed, _unrecorded)
        {
            Entries = reply.Entries,
            Session = reply.Session,
        };

    /// <summary>A run's env reply once its line is written; a release whose line cannot be written becomes a refusal.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="record">Its line.</param>
    /// <returns>The reply to send.</returns>
    internal EnvReply Recorded(EnvReply reply, AuditRecord record) =>
        TryAppend(record) || reply.Set.Outcome != EnvOutcome.Resolved
            ? reply
            : new EnvReply(EnvResolved.Refused(reply.Set.Project, EnvOutcome.Unreadable, profile: reply.Set.Profile), _unrecorded);

    /// <summary>A terminal's edit once its line is written, saying whether it was.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="record">Its line.</param>
    /// <returns>The reply to send.</returns>
    /// <remarks>An edit releases nothing, and the owner asks whether the log <see cref="Opens"/> before it decides one.</remarks>
    internal EditReply Recorded(EditReply reply, AuditRecord record) =>
        reply with { Recorded = TryAppend(record) };

    /// <summary>A terminal's item lookup once its line is written; an answer whose line cannot be written is not given.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="record">Its line.</param>
    /// <returns>The reply to send, saying whether it was recorded.</returns>
    internal ItemExistsReply Recorded(ItemExistsReply reply, AuditRecord record) =>
        TryAppend(record) ? reply with { Recorded = true }
        : reply.Exists is null ? reply with { Recorded = false }
        : new ItemExistsReply(null, AuditMethod.Failed, _unrecorded);

    /// <summary>A save request's reply, saying whether its line was appended.</summary>
    internal SaveReply Recorded(SaveReply reply, AuditRecord record) =>
        reply with { Recorded = TryAppend(record) };

    /// <summary>A request for a value's reply, saying whether its line was appended; a granted one whose line was not is refused, carrying nothing.</summary>
    internal ValueReply Recorded(ValueReply reply, AuditRecord record) =>
        TryAppend(record)
            ? reply with { Recorded = true }
            : new ValueReply(AuditDecision.Denied, AuditMethod.Failed, _unrecorded) { Session = reply.Session };

    /// <summary>An item change's reply, saying whether its line was appended.</summary>
    internal ItemChangeReply Recorded(ItemChangeReply reply, AuditRecord record) =>
        reply with { Recorded = TryAppend(record) };

    /// <summary>A browser's list once its line is written; names whose line cannot be written are not sent.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="record">Its line.</param>
    /// <returns>The reply to send.</returns>
    internal BrowserListReply Recorded(BrowserListReply reply, AuditRecord record) =>
        TryAppend(record) ? reply : new BrowserListReply(BrowserOutcome.Refused, _unrecorded);

    /// <summary>A browser's release once all its lines are written together; a login whose line cannot be written is refused.</summary>
    /// <param name="reply">The reply as it will leave.</param>
    /// <param name="records">The release's lines.</param>
    /// <returns>The reply to send.</returns>
    internal BrowserFillReply Recorded(BrowserFillReply reply, IReadOnlyList<AuditRecord> records) =>
        records.Count == 0 || TryAppendAll(records) || reply.Logins.Count == 0
            ? reply
            : new BrowserFillReply(BrowserOutcome.Refused, _unrecorded);

    /// <summary>Writes the line of something the owner did that released nothing and answers nobody, such as a merge it saved.</summary>
    /// <param name="record">Its line.</param>
    /// <returns>Whether it was written.</returns>
    internal bool Recorded(AuditRecord record) => TryAppend(record);

    private AuditPlace Identified(AuditPlace place)
    {
        try
        {
            return vault?.Invoke() is { } open ? place.IdentifiedIn(open) : place;
        }
        catch (ObjectDisposedException)
        {
            // The vault locked meanwhile, and the line is still owed.
            return place;
        }
    }

    private AuditRecord Attributed(AuditRecord record) => record with
    {
        Caller = record.Caller ?? PipeCaller.Current,
        Request = record.Request ?? AuditRequest.Current,
        // Another vault's project may share its name with one here.
        Args = record is { ReleasedFrom: null, Args.Place: { } place } ? record.Args with { Place = Identified(place) } : record.Args,
    };

    private bool TryAppendAll(IReadOnlyList<AuditRecord> records)
    {
        try
        {
            return audit() is { } log && log.TryAppendAll([.. records.Select(Attributed)], out _);
        }
        catch (ObjectDisposedException)
        {
            // The owner closed its log as the session ended.
            return false;
        }
    }

    private bool TryAppend(AuditRecord record)
    {
        try
        {
            return audit() is { } log && log.TryAppend(Attributed(record), out _);
        }
        catch (ObjectDisposedException)
        {
            // The owner closed its log as the session ended.
            return false;
        }
    }
}
