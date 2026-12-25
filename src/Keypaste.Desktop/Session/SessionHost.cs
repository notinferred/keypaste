using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;

namespace Keypaste.Desktop.Session;

/// <summary>
/// Serves the unlocked vault on its endpoint while the session is unlocked, so a
/// <c>keypaste mcp</c> configured for that vault reaches this process.
/// </summary>
/// <remarks>
/// <para>
/// Listing is answered under the bridge's own exposure and the agent's settings, and a credential
/// request, or a <c>keypaste run --session</c> request for an env set, is put to the person through the
/// channel the app composes, which launch makes ask in a prompt window of its own,
/// unless the person set the agent to Automatic for what it asked. A change to an agent's settings
/// that the person confirms, or one that gives it nothing more, is saved through the session's own save.
/// </para>
/// <para>
/// Everything that answers agents is built per unlock and belongs to that unlock's
/// <see cref="SessionLifetime"/>, so a lock withdraws what is waiting,
/// before the listeners stop.
/// </para>
/// <para>
/// A failure to listen does not stop the unlock. The app is a password manager without MCP,
/// which is opt-in; the failure is reported instead of the endpoint.
/// </para>
/// <para>
/// Where the app's Runs go through Terminal, each unlock is also served on a <see cref="LaunchEndpoint"/>,
/// under a name this host picks once, which only the run Terminal starts asks, so a Run starts whatever
/// agents meet: its authority is built before either endpoint is bound, and each failure to bind is
/// reported apart.
/// </para>
/// <para>
/// Every request answered is recorded in the home's audit log before its reply leaves. A log that
/// cannot be opened does not stop the unlock either: each request is refused before anybody is asked,
/// and the next one tries the log again, so mending the file needs no new unlock. A Run, which writes a
/// line on every platform, tries it the same way before its card.
/// </para>
/// </remarks>
internal sealed class SessionHost : IDisposable
{
    /// <summary>What an agent's settings changed in this app are recorded as having been asked by.</summary>
    internal const string Surface = "keypaste app";

    private const string _notAnswering = "this app is not answering agents for this vault";

    private readonly AppVaultSession _session;
    private readonly string? _approverOverride;
    private readonly Func<IApprovalChannel> _approvals;
    private readonly Action? _requestLock;
    private readonly string? _launchName;
    private readonly OwnerPairings _pairings;
    private readonly Action<Exception>? _unexpected;
    private readonly PromptTurns? _turns;
    private readonly IPromptScreen? _screen;
    private readonly Func<IReadOnlyList<AuditCheckpointKey>>? _otherKeys;
    private readonly Func<IReadOnlyList<UnlockedVault>>? _otherVaults;
    private readonly Action<SessionAuthority>? _started;
    private readonly WaitingToUnlock? _line;
    private readonly Lock _gate = new();

    // Held while an unlock's owner starts or stops, which waits for its connections; the window reads under _gate meanwhile.
    private readonly Lock _changing = new();
    private Hosted? _hosted;
    private int _auditFailureTold;
    private bool _disposed;

    /// <param name="session">The session whose vault is served.</param>
    /// <param name="approverOverride">The value of <c>KEYPASTE_APPROVER</c>, or null.</param>
    /// <param name="approvals">Where a person is asked, per unlock.</param>
    /// <param name="requestLock">What <c>keypaste lock</c> runs, or null to refuse it.</param>
    /// <param name="servesLaunches">Whether each unlock is also served on a launch endpoint for the run Terminal starts.</param>
    /// <param name="unexpected">Told of an exception the owner refused a request for as one it could not complete, or null.</param>
    /// <param name="turns">The prompt queue every vault open in this app shares, or null for one of this vault's own.</param>
    /// <param name="screen">The prompt on screen every vault open in this app shares, which <see cref="ShowPrompt"/> and <see cref="IsAsking"/> read, or null for none.</param>
    /// <param name="otherKeys">The checkpoint keys of the other vaults open in this app, which write to the same log, or null for none.</param>
    /// <param name="pairings">This computer's browser pairings as every vault open in this app serves them, or null for this vault's alone.</param>
    /// <param name="otherVaults">The other vaults unlocked in this app, where a folder's project ID may be found, or null for none.</param>
    /// <param name="started">What a test does to each unlock's authority as it starts; nothing unless a test gives one.</param>
    /// <param name="line">The line this app's requests to a locked vault wait in, where a request waits for a reload too, or null for one of this vault's own.</param>
    internal SessionHost(
        AppVaultSession session,
        string? approverOverride,
        Func<IApprovalChannel> approvals,
        Action? requestLock = null,
        bool servesLaunches = false,
        Action<Exception>? unexpected = null,
        PromptTurns? turns = null,
        IPromptScreen? screen = null,
        Func<IReadOnlyList<AuditCheckpointKey>>? otherKeys = null,
        OwnerPairings? pairings = null,
        Func<IReadOnlyList<UnlockedVault>>? otherVaults = null,
        Action<SessionAuthority>? started = null,
        WaitingToUnlock? line = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(approvals);

        _session = session;
        _approverOverride = approverOverride;
        _approvals = approvals;
        _requestLock = requestLock;
        _unexpected = unexpected;
        _turns = turns;
        _screen = screen;
        _otherKeys = otherKeys;
        _otherVaults = otherVaults;
        _started = started;
        _line = line;
        _pairings = pairings ?? new OwnerPairings(BrowserPairings.In(session.Home));
        _pairings.Changed += OnPairingsChanged;
        _launchName = servesLaunches ? LaunchEndpoint.NewName() : null;

        _session.Opened += OnOpened;
        _session.EndpointEnds += OnEndpointEnds;

        if (_session.IsUnlocked)
        {
            Start();
        }
    }

    /// <summary>Raised, on whichever thread answered it, once a terminal's edit is saved in the vault.</summary>
    internal event EventHandler<EditDone>? TerminalEdited;

    /// <summary>Raised, on whichever thread made it, once a browser's pairing is made or removed for this computer.</summary>
    internal event EventHandler? PairingsChanged;

    /// <summary>Raised, on the thread that made the change, after an agent's Always allow that lasts until the vault locks is held or ends.</summary>
    internal event EventHandler? UntilLockedChanged;

    /// <summary>The endpoint being served, or null.</summary>
    internal string? Endpoint { get; private set; }

    /// <summary>Why nothing is being served for an unlocked vault, or null.</summary>
    internal string? Failure { get; private set; }

    /// <summary>Why no launch endpoint is served for an unlocked vault that should have one, or null.</summary>
    internal string? LaunchFailure { get; private set; }

    /// <summary>Why the audit log every request answered here is recorded in does not open now, tried as a request tries it, or null when it opens or nothing is served.</summary>
    internal string? AuditFailure
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.AuditFailure;
            }
        }
    }

    /// <summary>
    /// Why the audit log did not open when a request or a Run's check last tried it this unlock or, once open,
    /// why its last line could not be written, or null when it opened and wrote or nothing has tried it; reading
    /// it opens nothing, so an unlock alone creates no log.
    /// </summary>
    internal string? LastAuditFailure
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.LastAuditFailure;
            }
        }
    }

    /// <summary>Whether <see cref="LastAuditFailure"/> names a line that could not be written, not a log that will not open.</summary>
    internal bool LastAuditFailureIsWrite
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.LastAuditFailureIsWrite ?? false;
            }
        }
    }

    /// <summary>What the check of the audit log at this unlock against the vault's anchor found, or null while it runs or nothing is served.</summary>
    internal Core.Audit.AuditAnchorCheck? AuditAnchorCheck
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.AuditAnchorCheck;
            }
        }
    }

    /// <summary>Lets the vault's next save keep the log in use as its anchor after a failed check.</summary>
    internal void AcknowledgeAuditAnchor()
    {
        lock (_gate)
        {
            _hosted?.AcknowledgeAuditAnchor();
        }
    }

    /// <summary>Whether a failed check at this unlock is yet to be told to the person, true once per unlock.</summary>
    internal bool ClaimAnchorNews()
    {
        lock (_gate)
        {
            return _hosted?.ClaimAnchorNews() ?? false;
        }
    }

    /// <summary>
    /// Whether this failure of the audit log is yet to be told to the person, true once until a line is written,
    /// so agents retrying and a lock and unlock with the log still broken tell it no more.
    /// </summary>
    internal bool ClaimAuditFailureNews() => Interlocked.Exchange(ref _auditFailureTold, 1) == 0;

    /// <summary>
    /// The session agents reaching <see cref="Endpoint"/> would be answered under, read from the
    /// authority answering them, or null when nothing here answers.
    /// </summary>
    /// <remarks>
    /// Null once the accept loop has ended, and whenever the authority would refuse a request as
    /// locked, whatever a pipe of that name would accept.
    /// </remarks>
    internal (string Session, string Endpoint)? Serving
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.Serving is { } session && Endpoint is { } endpoint ? (session, endpoint) : null;
            }
        }
    }

    /// <summary>
    /// The session the run Terminal starts would be answered under on the launch endpoint, read from the
    /// authority answering it, or null when nothing here answers it.
    /// </summary>
    /// <remarks>Null once the launch endpoint's accept loop has ended, whatever the vault's endpoint does.</remarks>
    internal string? Launching
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.Launching;
            }
        }
    }

    /// <summary>Ends the denial an Activity line names, as Let it ask again does; false while locked or when it named none.</summary>
    /// <returns>Whether a denial ended.</returns>
    internal bool LetAskAgain(string session, string requester, string requesterLabel, string where, string variable) =>
        Current()?.LetAskAgain(session, requester, requesterLabel, where, variable) == true;

    /// <summary>Ends every shell's Allow in this terminal for a stage that was renamed; none while locked.</summary>
    /// <returns>How many ended.</returns>
    internal int EndShellGrants(ShellGrantScope gone) => Current()?.EndShellGrants(gone) ?? 0;

    private Hosted? Current()
    {
        lock (_gate)
        {
            return _hosted;
        }
    }

    /// <summary>The rules the authority answering agents decides by, and why the file's are ignored when they are.</summary>
    /// <param name="rules">The rules, when something here answers agents and the file could be read.</param>
    /// <param name="ignored">Why the file's rules are ignored, or null.</param>
    /// <returns>Whether they were read.</returns>
    internal bool TryRules([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Core.Agents.AgentRules? rules, out string? ignored)
    {
        Hosted? hosted;

        lock (_gate)
        {
            hosted = _hosted;
        }

        rules = null;
        ignored = null;

        // Outside the lock, which a lock of the session takes: checking the seal reads the session's vault.
        return hosted is not null && hosted.TryRules(out rules, out ignored);
    }

    /// <summary>An item a remembered answer names, as every prompt shows it, or null when nothing here answers agents or no live item has that UUID.</summary>
    /// <param name="item">The UUID as hex.</param>
    /// <returns>The item's name now.</returns>
    internal string? ItemShown(string item)
    {
        Hosted? hosted;

        lock (_gate)
        {
            hosted = _hosted;
        }

        return hosted?.ItemShown(item);
    }

    /// <summary>What the items and projects that activity lines hold by ID are called now; no names while nothing here answers agents.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The names.</returns>
    internal Core.Audit.AuditNames NamesNow(IEnumerable<Core.Audit.AuditEntry> lines)
    {
        Hosted? hosted;

        lock (_gate)
        {
            hosted = _hosted;
        }

        return hosted?.NamesNow(lines) ?? Core.Audit.AuditNames.None;
    }

    /// <summary>The Always allows one agent holds until the vault locks, none while nothing here answers agents.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>Its answers.</returns>
    internal IReadOnlyList<Core.Approval.UntilLockedAnswer> UntilLockedOf(string agent)
    {
        Hosted? hosted;

        lock (_gate)
        {
            hosted = _hosted;
        }

        return hosted?.UntilLockedOf(agent) ?? [];
    }

    /// <summary>Every agent's Always allows held until the vault locks, none while nothing here answers agents.</summary>
    /// <returns>The answers.</returns>
    internal IReadOnlyList<Core.Approval.UntilLockedAnswer> UntilLockedHeld()
    {
        Hosted? hosted;

        lock (_gate)
        {
            hosted = _hosted;
        }

        return hosted?.UntilLockedHeld() ?? [];
    }

    /// <summary>Ends every Always allow one agent holds until the vault locks, and records each; its saved rules stay.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>How many ended.</returns>
    internal int EndUntilLocked(string agent)
    {
        Hosted? hosted;

        lock (_gate)
        {
            hosted = _hosted;
        }

        return hosted?.EndUntilLocked(agent) ?? 0;
    }

    /// <summary>Ends an Always allow that lasts until the vault locks, as the person's Forget does, and records it.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>Whether it was held.</returns>
    internal bool ForgetUntilLocked(Core.Approval.UntilLockedAnswer answer)
    {
        Hosted? hosted;

        lock (_gate)
        {
            hosted = _hosted;
        }

        return hosted?.ForgetUntilLocked(answer) ?? false;
    }

    /// <summary>Changes this computer's agent rules for the person at this app, sealed and recorded as keypaste app.</summary>
    /// <param name="agent">The agent the change is about.</param>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <returns>Whether it was made, and keypaste's words.</returns>
    internal RulesChangeReply ChangeRules(string agent, Func<Core.Agents.AgentRules, Core.Agents.AgentRules> change)
    {
        Hosted? hosted;

        lock (_gate)
        {
            hosted = _hosted;
        }

        return hosted?.ChangeRules(agent, change) ?? new RulesChangeReply(false, _notAnswering);
    }

    /// <summary>What the authority answering agents has waiting for a person and has granted.</summary>
    /// <remarks>Nothing once the accept loop has ended or the lifetime it answers for has.</remarks>
    internal ApproverActivity Activity
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.Activity ?? ApproverActivity.None;
            }
        }
    }

    /// <summary>The bridges attached to the live session that said who their client is.</summary>
    internal IReadOnlyList<ConnectedClient> Clients
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.Clients ?? [];
            }
        }
    }

    /// <summary>What the live session has released, newest first.</summary>
    internal IReadOnlyList<ReleaseSeen> Released
    {
        get
        {
            lock (_gate)
            {
                return _hosted?.Released ?? [];
            }
        }
    }

    /// <summary>
    /// Brings the prompt waiting for the person forward with its allows disarmed for another second.
    /// Called on the UI thread; nothing on the endpoint reaches it.
    /// </summary>
    /// <returns>Whether a prompt was waiting on screen.</returns>
    internal bool ShowPrompt()
    {
        lock (_gate)
        {
            if (_hosted is null)
            {
                return false;
            }
        }

        return _screen?.BringForward() == true;
    }

    /// <summary>Whether a prompt waits for the person's answer on screen.</summary>
    internal bool IsAsking
    {
        get
        {
            lock (_gate)
            {
                return _hosted is not null && _screen?.IsAsking == true;
            }
        }
    }

    /// <summary>The pairings this computer holds for the unlocked vaults, with when each was last proven; none while nothing here answers browsers.</summary>
    internal IReadOnlyList<PairingRow> Pairings()
    {
        SessionBrowsers? browsers;

        lock (_gate)
        {
            browsers = _hosted?.Browsers;
        }

        // Outside the lock, which a lock of the session takes: listing reads the session's vault.
        return browsers?.List() ?? [];
    }

    /// <summary>Removes a pairing for the person, saving it and recording it.</summary>
    /// <param name="id">The pairing's name.</param>
    /// <returns>Whether it was removed, and why not.</returns>
    internal PairingRemoval RemovePairing(string id)
    {
        SessionBrowsers? browsers;

        lock (_gate)
        {
            browsers = _hosted?.Browsers;
        }

        return browsers?.Remove(id) ?? new PairingRemoval(false, _notAnswering);
    }

    /// <summary>The sign-in frames of other sites the person trusted for this computer's pairings; none while nothing here answers browsers.</summary>
    internal IReadOnlyList<FrameTrust> FrameTrusts()
    {
        SessionBrowsers? browsers;

        lock (_gate)
        {
            browsers = _hosted?.Browsers;
        }

        // Outside the lock, which a lock of the session takes: listing reads the session's vault.
        return browsers?.FrameTrusts() ?? [];
    }

    /// <summary>Removes the person's trust of a sign-in frame, saving it and recording it.</summary>
    /// <param name="trust">The trust, as <see cref="FrameTrusts"/> listed it.</param>
    /// <returns>Whether it was removed, and why not.</returns>
    internal PairingRemoval RemoveFrameTrust(FrameTrust trust)
    {
        SessionBrowsers? browsers;

        lock (_gate)
        {
            browsers = _hosted?.Browsers;
        }

        return browsers?.RemoveFrameTrust(trust) ?? new PairingRemoval(false, _notAnswering);
    }

    /// <summary>Issues the pass a Run started in the app hands the <c>keypaste run --session</c> Terminal starts on macOS.</summary>
    /// <param name="claim">The request the app named, and the set it resolved.</param>
    /// <param name="lifetimeId">The session the Run was started in.</param>
    /// <returns>The pass and the launch endpoint that run must ask, read together, or null when no launch endpoint listens or that session has ended.</returns>
    internal (string Pass, string Endpoint)? IssueLaunch(LaunchClaim claim, string lifetimeId)
    {
        lock (_gate)
        {
            return _hosted?.IssueLaunch(claim, lifetimeId);
        }
    }

    /// <summary>Forgets a pass Terminal was never handed.</summary>
    /// <param name="pass">The pass <see cref="IssueLaunch"/> returned.</param>
    internal void WithdrawLaunch(string pass)
    {
        lock (_gate)
        {
            _hosted?.WithdrawLaunch(pass);
        }
    }

    /// <summary>Records a Run the app starts itself on Windows and Linux in the authority's log, before the terminal starts.</summary>
    /// <param name="set">The set released.</param>
    /// <param name="lifetimeId">The session the Run was started in.</param>
    /// <param name="pressed">Whether the press of Run was the answer, with no card shown.</param>
    /// <param name="opensTerminal">Whether the press was Open terminal rather than Run.</param>
    /// <returns>Whether the line was written; false when nothing is hosted for that session.</returns>
    internal bool RecordRun(Core.EnvResolved set, string lifetimeId, bool pressed, bool opensTerminal)
    {
        lock (_gate)
        {
            return _hosted?.RecordRun(set, lifetimeId, pressed, opensTerminal) == true;
        }
    }

    private void OnOpened(object? sender, EventArgs e) => Start();

    private void OnEndpointEnds(object? sender, EventArgs e) => Stop(onlyEnded: true);

    private void Start()
    {
        lock (_changing)
        {
            Stop(onlyEnded: false);

            lock (_gate)
            {
                StartUnderGate();
            }
        }
    }

    private void StartUnderGate()
    {
        if (_disposed || _session.Identity is not { } vault || _session.Lifetime is not { } lifetime)
        {
            return;
        }

        var hosted = Hosted.Start(vault, _session, lifetime, _approvals(), _requestLock, _pairings, _approverOverride, _launchName, done => TerminalEdited?.Invoke(this, done), () => Volatile.Write(ref _auditFailureTold, 0), _unexpected, _turns, _otherKeys, _otherVaults, _started, _line, () => UntilLockedChanged?.Invoke(this, EventArgs.Empty));
        _hosted = hosted;

        // The authority answering agents merges another program's save, so its withdrawal and its line are the merge's.
        _session.MergeThrough(lifetime, hosted.Merge);
        Endpoint = hosted.Endpoint;
        Failure = hosted.Failure;
        LaunchFailure = hosted.LaunchFailure;
    }

    /// <summary>Stops the owner of an unlock and waits for its connections to end.</summary>
    /// <param name="onlyEnded">Whether to leave one whose unlock is still live, as when the vault opened again before its last lock got here.</param>
    private void Stop(bool onlyEnded)
    {
        lock (_changing)
        {
            Hosted? hosted;

            lock (_gate)
            {
                hosted = _hosted;

                if (onlyEnded && hosted is { Lifetime.IsLive: true })
                {
                    return;
                }

                _hosted = null;
                Endpoint = null;
                Failure = null;
                LaunchFailure = null;
            }

            if (hosted is not null)
            {
                _session.MergeThrough(hosted.Lifetime, null);
                hosted.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _session.Opened -= OnOpened;
        _session.EndpointEnds -= OnEndpointEnds;
        _pairings.Changed -= OnPairingsChanged;
        Stop(onlyEnded: false);
    }

    /// <summary>What saving an edit through a session's own save came to, as an owner's write reports it.</summary>
    /// <param name="written">The session's write.</param>
    /// <returns>The save.</returns>
    internal static AgentSave Saved(WriteResult<bool> written) => written.Outcome switch
    {
        WriteOutcome.Saved => AgentSave.Saved,
        WriteOutcome.NothingToSave => AgentSave.Unchanged,
        WriteOutcome.Locked => AgentSave.LockedFirst,
        WriteOutcome.ChangedOnDisk => new AgentSave(AgentSaveOutcome.ChangedOnDisk, "another program changed the vault since the app opened it; reload it in the app first"),
        _ => new AgentSave(AgentSaveOutcome.Failed, written.Why ?? "the vault could not be saved"),
    };

#pragma warning disable RS0030 // The owner makes the share service's client for a terminal's share and share revoke, as the shell does for its share sheet.
    private static readonly ConditionalWeakTable<InternetAccess, HttpMessageHandler> _serviceTransports = [];

    /// <summary>The app's transport to keypaste's services, which nobody disposes.</summary>
    /// <param name="internet">The app's way to the internet; its transport lasts as long.</param>
    /// <remarks>No lock closes it, so a share link the service makes just as the vault locks can still be withdrawn.</remarks>
    internal static HttpMessageHandler ServiceTransport(InternetAccess internet) => _serviceTransports.GetValue(internet, ShareClient.CreateTransport);

    /// <summary>
    /// The share service a terminal's share and share revoke go through, saving through the save it is given: links are made on the
    /// service the app's share sheet uses and ended on the host their record names; null where that sheet says sharing is off.
    /// </summary>
    private static Func<Func<Action<Core.Vault>, string?>, ShareService>? TerminalShares(AppVaultSession session, string auditPath) =>
        ShareEndpoint.TryResolve(null, Environment.GetEnvironmentVariable(ShareEndpoint.EnvironmentVariable), out var endpoint, out _)
            ? save => new ShareService(
                new ShareClient(ServiceTransport(session.Internet), endpoint),
                session.Clock,
                KeypasteHome.Resolve(session.Home),
                AuditActor.Terminal,
                () => AuditLog.TryOpen(auditPath, session.Clock, out var log, out _) ? log : null)
            {
                Save = save,
            }
            : null;
#pragma warning restore RS0030

    private void OnPairingsChanged(object? sender, EventArgs e) => PairingsChanged?.Invoke(this, e);

    /// <summary>What answers for one unlock, and the endpoints it is served on.</summary>
    private sealed class Hosted : IDisposable
    {
        private readonly SessionServer _server;
        private readonly AppVaultSession _session;
        private readonly AuditOpener _audit;
        private readonly LaunchEndpoint? _launches;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task? _agents;
        private readonly Task? _launching;

        private Hosted(SessionServer server, AppVaultSession session, SessionLifetime lifetime, AuditOpener audit, string? endpoint, string? failure, LaunchEndpoint? launches, string? launchFailure)
        {
            _server = server;
            _session = session;
            Lifetime = lifetime;
            _audit = audit;
            _launches = launches;
            Endpoint = endpoint;
            Failure = failure;
            LaunchFailure = launchFailure;
            _agents = endpoint is null ? null : server.RunAsync(_stop.Token);
            _launching = launches?.RunAsync(_stop.Token);
        }

        /// <summary>The unlock this answers for.</summary>
        internal SessionLifetime Lifetime { get; }

        /// <summary>The vault's endpoint, or null when it could not be bound.</summary>
        internal string? Endpoint { get; }

        internal string? Failure { get; }

        internal string? LaunchFailure { get; }

        internal string? AuditFailure => _audit.Failure;

        internal string? LastAuditFailure => _audit.LastFailure;

        internal bool LastAuditFailureIsWrite => _audit.LastFailureIsWrite;

        internal Core.Audit.AuditAnchorCheck? AuditAnchorCheck => _server.AuditAnchorCheck;

        internal void AcknowledgeAuditAnchor() => _server.AcknowledgeAuditAnchor();

        /// <summary>Whether a failed check of the log against the vault's anchor, at unlock or at a save, is yet to be told to the person, true once for each.</summary>
        internal bool ClaimAnchorNews() =>
            _server.AuditAnchorCheck is { } check && (int)check != Interlocked.Exchange(ref _anchorTold, (int)check);

        private int _anchorTold = -1;

        /// <summary>The session the authority answers agents under while the vault's endpoint still accepts, or null.</summary>
        internal string? Serving => AnswersAgents ? _server.Authority.Serving : null;

        /// <summary>The session the authority answers the run Terminal starts under while the launch endpoint still accepts, or null.</summary>
        internal string? Launching => _launching is { IsCompleted: false } ? _server.Authority.Serving : null;

        internal bool LetAskAgain(string session, string requester, string requesterLabel, string where, string variable) =>
            _server.Authority.LetAskAgain(session, requester, requesterLabel, where, variable);

        internal int EndShellGrants(ShellGrantScope gone) => _server.Authority.EndShellGrants(gone);

        internal ApproverActivity Activity => AnswersAgents ? _server.Authority.Activity : ApproverActivity.None;

        internal bool TryRules([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Core.Agents.AgentRules? rules, out string? ignored)
        {
            rules = null;
            ignored = null;
            return AnswersAgents && _server.Authority.TryRules(out rules, out ignored);
        }

        internal string? ItemShown(string item) => AnswersAgents ? _server.Authority.ItemShown(item) : null;

        internal Core.Audit.AuditNames NamesNow(IEnumerable<Core.Audit.AuditEntry> lines) => AnswersAgents ? _server.Authority.NamesNow(lines) : Core.Audit.AuditNames.None;

        internal IReadOnlyList<Core.Approval.UntilLockedAnswer> UntilLockedOf(string agent) => AnswersAgents ? _server.Authority.UntilLockedOf(agent) : [];

        internal bool ForgetUntilLocked(Core.Approval.UntilLockedAnswer answer) => AnswersAgents && _server.Authority.ForgetUntilLocked(answer);

        internal IReadOnlyList<Core.Approval.UntilLockedAnswer> UntilLockedHeld() => AnswersAgents ? _server.Authority.UntilLockedHeld() : [];

        internal int EndUntilLocked(string agent) => AnswersAgents ? _server.Authority.EndUntilLocked(agent) : 0;

        internal RulesChangeReply ChangeRules(string agent, Func<Core.Agents.AgentRules, Core.Agents.AgentRules> change) =>
            AnswersAgents ? _server.Authority.ChangeRules(agent, change, Surface, out _) : new RulesChangeReply(false, _notAnswering);

        internal IReadOnlyList<ConnectedClient> Clients => AnswersAgents ? _server.Authority.Clients : [];

        internal IReadOnlyList<ReleaseSeen> Released => _server.Authority.Released;

        /// <summary>What pairs a browser for this unlock while the vault's endpoint still accepts, or null.</summary>
        internal SessionBrowsers? Browsers => AnswersAgents ? _server.Browsers : null;

        private bool AnswersAgents => _agents is { IsCompleted: false };

        internal (string Pass, string Endpoint)? IssueLaunch(LaunchClaim claim, string lifetimeId) =>
            _launches is { } launches && _launching is { IsCompleted: false } && _server.Authority.IssueLaunch(claim, lifetimeId) is { } pass
                ? (pass, launches.Name)
                : null;

        internal void WithdrawLaunch(string pass) => _server.Authority.WithdrawLaunch(pass);

        internal bool RecordRun(Core.EnvResolved set, string lifetimeId, bool pressed, bool opensTerminal) => _server.Authority.RecordAppRun(set, lifetimeId, pressed, opensTerminal);

        internal Core.VaultMergeSave Merge(Core.Vault open, Func<Core.Vault, bool> swap) => _server.Authority.Merge(open, swap, Surface);

        /// <summary>Builds the unlock's authority, then binds its launch endpoint when it has one and the vault's endpoint, each reporting why it could not be bound.</summary>
        internal static Hosted Start(
            VaultIdentity vault,
            AppVaultSession session,
            SessionLifetime lifetime,
            IApprovalChannel channel,
            Action? requestLock,
            OwnerPairings pairings,
            string? approverOverride,
            string? launchName,
            Action<EditDone> edited,
            Action auditWritten,
            Action<Exception>? unexpected,
            PromptTurns? turns,
            Func<IReadOnlyList<AuditCheckpointKey>>? otherKeys,
            Func<IReadOnlyList<UnlockedVault>>? otherVaults,
            Action<SessionAuthority>? started,
            WaitingToUnlock? line,
            Action? untilLockedChanged = null)
        {
            var auditPath = KeypasteHome.AuditPath(session.Home);
            AuditOpener? audit = new(auditPath, auditWritten);
            SessionServer? server = null;
            LaunchEndpoint? launches = null;

            try
            {
                server = SessionServer.Build(new SessionServerOptions
                {
                    Vault = vault,
                    Lifetime = lifetime,
                    CurrentLifetime = () => session.Lifetime,
                    UnlockedFor = session.UnlockedFor,
                    Channel = channel,
                    Turns = turns,
                    Line = line,
                    OtherCheckpointKeys = otherKeys ?? (() => []),
                    Rules = new SealedAgentRules(
                        AgentRulesFile.For(session.Home, vault),
                        () => session.UnlockedFor(lifetime),
                        edit => Saved(session.WriteFor(lifetime, edit, changed => changed)),
                        AgentRulesFile.Shared(session.Home),
                        () => session.SayNotSaved(lifetime, DroppedEdit.Of(vault, Resources.Strings.AgentRules))),
                    Folders = Core.Projects.FolderAllowances.For(
                        session.Home,
                        vault,
                        () => session.UnlockedFor(lifetime),
                        edit => Saved(session.WriteFor(lifetime, edit, changed => changed)),
                        session.FoldersNotKept(lifetime, vault)),
                    SaveVault = edit => Saved(session.WriteFor(lifetime, edit, changed => changed)),
                    OtherVaults = otherVaults,
                    Audit = audit.Open,
                    AuditPath = auditPath,
                    KeepLogDays = () => Core.Settings.LogRetention.KeptDays(session.Home),
                    IsOffline = () => session.Internet.IsOffline,
                    LockNow = requestLock,
                    Clock = session.Clock,

                    // A terminal's edit, once the person allows it in the prompt window, is saved
                    // through this session, never on a later unlock's vault.
                    WriteEdit = (asked, edit) => Saved(session.WriteFor(asked, edit, changed => changed)),
                    Edited = edited,
                    Unexpected = unexpected,

                    // A terminal's share and share revoke make and end links as the share sheet does, recording them through this session's save.
                    Shares = TerminalShares(session, auditPath),

                    // A browser pairs once the person confirms the code it shows, for every vault open in this app.
                    BrowserPairings = pairings,
                    PairingNotKept = () => session.SayNotSaved(lifetime, DroppedEdit.Of(vault, Resources.Strings.BrowserPairings)),
                });
                started?.Invoke(server.Authority);

                if (untilLockedChanged is not null)
                {
                    server.Authority.UntilLockedChanged += (_, _) => untilLockedChanged();
                }

                string? launchFailure = null;

                if (launchName is not null)
                {
                    try
                    {
                        launches = LaunchEndpoint.Listen(launchName, server.Authority);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException)
                    {
                        launchFailure = $"keypaste could not open a private connection for Terminal: {ex.Message}";
                    }
                }

                var (endpoint, failure) = BindForAgents(server, approverOverride, vault);
                var hosted = new Hosted(server, session, lifetime, audit, endpoint, failure, launches, launchFailure);
                audit = null;
                server = null;
                launches = null;
                return hosted;
            }
            finally
            {
                launches?.Dispose();
                server?.Dispose();
                audit?.Dispose();
            }
        }

        /// <summary>Binds the vault's endpoint, returning its name, or why it could not be bound.</summary>
        private static (string? Endpoint, string? Failure) BindForAgents(SessionServer server, string? approverOverride, VaultIdentity vault)
        {
            string pipe;

            try
            {
                pipe = ApproverEndpoint.Resolve(null, approverOverride, vault)!;
            }
            catch (ArgumentException ex)
            {
                return (null, $"the {ApproverEndpoint.EnvironmentVariable} setting cannot name a pipe: {ex.Message}");
            }

            if (ApproverEndpoint.SocketPathProblem(pipe) is { } problem)
            {
                return (null, $"keypaste could not listen for agents: {problem}");
            }

            try
            {
                server.Bind(pipe);
                return (pipe, null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SocketException)
            {
                return (null, $"keypaste could not listen for agents: {ex.Message}");
            }
        }

        /// <summary>Stops answering, waits for the connections to end, and closes the audit log once the lock has finished: a merge it left to finish still writes its line.</summary>
        public void Dispose()
        {
            _stop.Cancel();

            // No time limit: reads end on the stop token, each delivery ends a second after it, and every handler must finish once withdrawn or stopped.
            Stopped(_agents);
            Stopped(_launching);

            _server.Dispose();
            _launches?.Dispose();
            _stop.Dispose();

            var finished = _session.LockFinished;

            if (finished.IsCompleted)
            {
                _audit.Dispose();
            }
            else
            {
                _ = finished.ContinueWith(_ => _audit.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }

        private static void Stopped(Task? accepting)
        {
            try
            {
                accepting?.Wait();
            }
            catch (AggregateException)
            {
                // Stopping is the answer either way; a connection that faulted has already ended.
            }
        }
    }

    /// <summary>
    /// The home's audit log, opened at the first request or a Run's check before its card, so an
    /// unlock alone creates no log, and tried again at the next after an open that failed.
    /// </summary>
    private sealed class AuditOpener(string path, Action written) : IDisposable
    {
        private readonly Lock _gate = new();
        private AuditLog? _log;
        private string? _lastFailure;
        private string? _lastWriteFailure;
        private bool _disposed;

        /// <summary>Why the log does not open now, or null when it opens.</summary>
        internal string? Failure => TryOpen(out var failure) is null ? failure : null;

        /// <summary>Why the log did not open when it was last tried or, once open, why its last line was not written; null when neither failed; reading it opens nothing.</summary>
        internal string? LastFailure
        {
            get
            {
                lock (_gate)
                {
                    return _lastFailure ?? _lastWriteFailure;
                }
            }
        }

        /// <summary>Whether <see cref="LastFailure"/> names a line not written, which a log that will not open comes before.</summary>
        internal bool LastFailureIsWrite
        {
            get
            {
                lock (_gate)
                {
                    return _lastFailure is null && _lastWriteFailure is not null;
                }
            }
        }

        /// <summary>The log, or null while it cannot be opened, which refuses every request.</summary>
        internal AuditLog? Open() => TryOpen(out _);

        private AuditLog? TryOpen(out string? failure)
        {
            lock (_gate)
            {
                failure = null;

                if (_log is null && !_disposed)
                {
                    if (AuditLog.TryOpen(path, TimeProvider.System, out var log, out var error))
                    {
                        _log = log;
                        log.AppendFinished += NoteAppend;
                    }
                    else
                    {
                        failure = error;
                    }

                    _lastFailure = failure;
                }

                return _log;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _log?.Dispose();
                _log = null;
            }
        }

        private void NoteAppend(string? failure)
        {
            lock (_gate)
            {
                _lastWriteFailure = failure;
            }

            if (failure is null)
            {
                written();
            }
        }
    }
}
