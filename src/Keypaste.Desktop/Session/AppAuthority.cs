using Keypaste.Core.Approval;
using Keypaste.Core.Requests;

namespace Keypaste.Desktop.Session;

/// <summary>
/// The app's session authority: the unlocked session and the endpoints it is served on, started,
/// held and ended together.
/// </summary>
/// <remarks>
/// <para>
/// Launch composes exactly this, and so does <c>Keypaste.AppDriver hold</c>, so the gates that drive
/// real agents against the app run what a person runs.
/// </para>
/// <para>
/// <see cref="Status"/> is read from the authority answering agents, never from whether a pipe of
/// the vault's name accepts a connection: another process can listen on a name, and a listener can
/// outlive the lifetime it answered for.
/// </para>
/// </remarks>
internal sealed class AppAuthority : IDisposable
{
    private readonly SessionHost _host;

    /// <param name="session">The session the app unlocks, which this now owns.</param>
    /// <param name="approverOverride">The value of <c>KEYPASTE_APPROVER</c>, or null.</param>
    /// <param name="approvals">Where a person is asked, per unlock: launch passes one that asks in a prompt window of its own.</param>
    /// <param name="requestLock">What <c>keypaste lock</c> runs: launch passes <see cref="RequestLock"/>; null refuses it.</param>
    /// <param name="unexpected">Keeps a report of an exception a catch-everything block caught at a site it names, or null.</param>
    /// <param name="turns">The prompt queue every vault open in this app shares, or null for one of this vault's own.</param>
    /// <param name="screen">The prompt on screen every vault open in this app shares, which <see cref="ShowPrompt"/> and <see cref="IsAsking"/> read, or null for none.</param>
    /// <param name="otherKeys">The checkpoint keys of the other vaults open in this app, or null for none.</param>
    /// <param name="pairings">This computer's browser pairings as every vault open in this app serves them, or null for this vault's alone.</param>
    /// <param name="started">What a test does to each unlock's authority as it starts; nothing unless a test gives one.</param>
    /// <param name="line">The line this app's requests to a locked vault wait in, where a request waits for a reload too, or null for one of this vault's own.</param>
    /// <param name="unanswered">Where the requests nobody answered are listed, or null to end each with its card.</param>
    /// <param name="saveEnded">Told how each save the person allowed for an agent ended, or null.</param>
    internal AppAuthority(
        AppVaultSession session,
        string? approverOverride,
        Func<IApprovalChannel> approvals,
        Action? requestLock = null,
        Action<Exception, string>? unexpected = null,
        PromptTurns? turns = null,
        IPromptScreen? screen = null,
        Func<IReadOnlyList<Core.Audit.AuditCheckpointKey>>? otherKeys = null,
        Core.Ownership.OwnerPairings? pairings = null,
        Action<Core.Ownership.SessionAuthority>? started = null,
        Core.Ownership.WaitingToUnlock? line = null,
        UnansweredRequests? unanswered = null,
        Action<Core.Ownership.SaveEnd>? saveEnded = null)
    {
        ArgumentNullException.ThrowIfNull(session);

        Session = session;
        _host = new SessionHost(
            session,
            approverOverride,
            approvals,
            requestLock,
            unexpected: unexpected is null ? null : exception => unexpected(exception, CrashSites.OwnerSite),
            turns,
            screen,
            otherKeys,
            pairings,
            started,
            line,
            unanswered,
            saveEnded);
    }

    /// <summary>What <c>keypaste lock</c> does to the app: locks the session as requested, started from the thread <paramref name="post"/> runs it on and run off it.</summary>
    /// <param name="session">The session to lock.</param>
    /// <param name="post">Runs an action on the UI thread; launch posts through the dispatcher.</param>
    /// <returns>The action the authority runs, answering once it has ended the session.</returns>
    internal static Action RequestLock(AppVaultSession session, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(post);

        return () => post(() => _ = session.LockAsync(VaultLockReason.Requested));
    }

    /// <summary>The session agents are answered from.</summary>
    internal AppVaultSession Session { get; }

    /// <inheritdoc cref="SessionHost.LetAskAgain"/>
    internal bool LetAskAgain(string session, string requester, string requesterLabel, string where, string variable) =>
        _host.LetAskAgain(session, requester, requesterLabel, where, variable);

    /// <summary>What agents configured for the vault meet here now.</summary>
    /// <remarks>
    /// Reading it is not activity. A session past its idle deadline reads as locked and locks, as an
    /// agent's request would find it.
    /// </remarks>
    internal AuthorityStatus Status
    {
        get
        {
            if (!Session.IsUnlocked)
            {
                return Session.HeldBy is { } holder ? new AuthorityStatus.HeldBy(holder) : new AuthorityStatus.Locked();
            }

            if (Session.Lifetime?.Id is not { } current)
            {
                return new AuthorityStatus.Locked();
            }

            if (_host.Serving is { } serving
                && string.Equals(serving.Session, current, StringComparison.Ordinal)
                && Session.Owner is { } owner)
            {
                return new AuthorityStatus.Serving(serving.Session, serving.Endpoint, owner);
            }

            return new AuthorityStatus.NotServing(_host.Failure ?? "keypaste is not listening for agents on this vault");
        }
    }

    /// <summary>Why the audit log the owner records a Run's request in does not open now, or null when it opens or no vault is unlocked here.</summary>
    /// <remarks>Tried through the owner's own opener, as the request will be, so a log mended since the last try needs no new unlock.</remarks>
    internal string? AuditFailure => _host.AuditFailure;

    /// <summary>Why the audit log did not open when a request last tried it or, once open, why its last line could not be written, so agents are refused until it does; null when it opened and wrote, nothing has tried it this unlock, or no vault is unlocked here.</summary>
    /// <remarks>Reading it opens nothing, so Agents can say it every second and an unlock alone still creates no log.</remarks>
    internal string? LastAuditFailure => _host.LastAuditFailure;

    /// <summary>Whether <see cref="LastAuditFailure"/> names a line that could not be written, not a log that will not open.</summary>
    internal bool LastAuditFailureIsWrite => _host.LastAuditFailureIsWrite;

    /// <summary>Whether this failure of the audit log is yet to be told to the person; true once until a line is written.</summary>
    internal bool ClaimAuditFailureNews() => _host.ClaimAuditFailureNews();

    /// <summary>What the check of the audit log at unlock against the vault's anchor found, or null while it runs.</summary>
    internal Core.Audit.AuditAnchorCheck? AuditAnchorCheck => _host.AuditAnchorCheck;

    /// <summary>Lets the vault's next save keep the log in use as its anchor after a failed check, once the person has seen it.</summary>
    internal void AcknowledgeAuditAnchor() => _host.AcknowledgeAuditAnchor();

    /// <summary>Whether a failed check at this unlock is yet to be told to the person, true once.</summary>
    internal bool ClaimAnchorNews() => _host.ClaimAnchorNews();

    /// <summary>What the authority answering agents has waiting for a person and has granted, never a value.</summary>
    /// <remarks>Nothing while it answers no session: a lock ends the lifetime that held both.</remarks>
    /// <summary>Raised, on whichever thread answered it, once a terminal's edit is saved in the vault.</summary>
    internal event EventHandler<EditDone>? TerminalEdited
    {
        add => _host.TerminalEdited += value;
        remove => _host.TerminalEdited -= value;
    }

    /// <summary>Raised, on whichever thread made it, once a browser's pairing is made or removed for this computer.</summary>
    internal event EventHandler? PairingsChanged
    {
        add => _host.PairingsChanged += value;
        remove => _host.PairingsChanged -= value;
    }

    internal ApproverActivity Activity => _host.Activity;

    /// <summary>The rules agents are decided by here, and why the file's are ignored when they are.</summary>
    /// <param name="rules">The rules, when this app answers agents and the file could be read.</param>
    /// <param name="ignored">Why the file's rules are ignored and the defaults hold, or null.</param>
    /// <returns>Whether they were read.</returns>
    internal bool TryRules([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Core.Agents.AgentRules? rules, out string? ignored) =>
        _host.TryRules(out rules, out ignored);

    /// <summary>An item a remembered answer names, as every prompt shows it, or null when no live item has that UUID.</summary>
    /// <param name="item">The UUID as hex.</param>
    /// <returns>The item's name now.</returns>
    /// <remarks>An answer held until the vault locks keeps its item's ID in lower case, and the vault names an item only by its upper-case ID.</remarks>
    internal string? ItemShown(string item) => _host.ItemShown(item.ToUpperInvariant());

    /// <inheritdoc cref="SessionHost.NamesNow"/>
    internal Core.Audit.AuditNames NamesNow(IEnumerable<Core.Audit.AuditEntry> lines) => _host.NamesNow(lines);

    /// <summary>The Always allows one agent holds until the vault locks, kept in memory only.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>Its answers, none while the vault is locked.</returns>
    internal IReadOnlyList<Core.Approval.UntilLockedAnswer> UntilLockedOf(string agent) => _host.UntilLockedOf(agent);

    /// <summary>Every agent's Always allows held until the vault locks, kept in memory only.</summary>
    /// <returns>The answers, none while the vault is locked.</returns>
    internal IReadOnlyList<Core.Approval.UntilLockedAnswer> UntilLockedHeld() => _host.UntilLockedHeld();

    /// <summary>Ends every Always allow one agent holds until the vault locks, and records each; its saved rules stay.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>How many ended.</returns>
    internal int EndUntilLocked(string agent) => _host.EndUntilLocked(agent);

    /// <summary>Raised, on the thread that made the change, after an agent's Always allow that lasts until the vault locks is held or ends.</summary>
    internal event EventHandler? UntilLockedChanged
    {
        add => _host.UntilLockedChanged += value;
        remove => _host.UntilLockedChanged -= value;
    }

    /// <summary>Raised, on whichever thread answered it, when a person chose Always allow on a card and it could not be kept, with why.</summary>
    internal event EventHandler<string>? AlwaysAllowNotKept
    {
        add => _host.AlwaysAllowNotKept += value;
        remove => _host.AlwaysAllowNotKept -= value;
    }

    /// <summary>Ends an Always allow that lasts until the vault locks, and records it.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>Whether it was held.</returns>
    internal bool ForgetUntilLocked(Core.Approval.UntilLockedAnswer answer) => _host.ForgetUntilLocked(answer);

    /// <summary>Changes this computer's agent rules, sealed with the vault's key and recorded.</summary>
    /// <param name="agent">The agent the change is about.</param>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <returns>Whether it was made, and keypaste's words.</returns>
    internal RulesChangeReply ChangeRules(string agent, Func<Core.Agents.AgentRules, Core.Agents.AgentRules> change)
    {
        var reply = _host.ChangeRules(agent, change);

        if (reply.Changed)
        {
            RulesChanged?.Invoke(this, EventArgs.Empty);
        }

        return reply;
    }

    /// <summary>Raised, on the thread that made it, once this app changed the agent rules, so what depends on them is read again.</summary>
    internal event EventHandler? RulesChanged;

    /// <summary>The pairings this computer holds for the unlocked vaults, with when each was last proven.</summary>
    internal IReadOnlyList<Core.Ownership.PairingRow> Pairings() => _host.Pairings();

    /// <summary>Removes a pairing for the person, saving and recording it.</summary>
    /// <param name="id">The pairing's name.</param>
    /// <returns>Whether it was removed, and why not.</returns>
    internal Core.Ownership.PairingRemoval RemovePairing(string id) => _host.RemovePairing(id);

    /// <summary>The sign-in frames of other sites the person trusted for this computer's pairings.</summary>
    internal IReadOnlyList<Core.Browser.FrameTrust> FrameTrusts() => _host.FrameTrusts();

    /// <summary>Removes the person's trust of a sign-in frame, saving and recording it.</summary>
    /// <param name="trust">The trust, as <see cref="FrameTrusts"/> listed it.</param>
    /// <returns>Whether it was removed, and why not.</returns>
    internal Core.Ownership.PairingRemoval RemoveFrameTrust(Core.Browser.FrameTrust trust) => _host.RemoveFrameTrust(trust);

    /// <summary>The MCP clients attached to the live session, as they describe themselves (display only).</summary>
    internal IReadOnlyList<Core.Clients.ConnectedClient> Clients => _host.Clients;

    /// <summary>What the live session has released, newest first, never a value.</summary>
    internal IReadOnlyList<Core.Ownership.ReleaseSeen> Released => _host.Released;

    /// <summary>
    /// Brings the prompt waiting for the person forward, with nothing focused and its allows disarmed for another
    /// second, for Show the prompt on Agents. Called on the UI thread; in this process only, so no
    /// agent or pipe message can raise a prompt.
    /// </summary>
    /// <returns>Whether a prompt was waiting on screen.</returns>
    internal bool ShowPrompt() => _host.ShowPrompt();

    /// <summary>Whether a prompt waits for the person's answer on screen; called on the UI thread.</summary>
    internal bool IsAsking => _host.IsAsking;

    /// <summary>Quits: the session locks before its endpoint stops, so what an agent has waiting is answered as locked rather than dropped with the endpoint.</summary>
    public void Dispose()
    {
        Session.Dispose();
        _host.Dispose();
    }

    /// <summary>Quits as <see cref="Dispose"/> does, on a thread of its own, so a window awaiting it keeps painting while the endpoint stops.</summary>
    /// <returns>Completes once the endpoint has stopped.</returns>
    internal Task QuitAsync() => AppVaultSession.OnItsOwnThread(Dispose);
}
