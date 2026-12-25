using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Launch;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// What a vault's owner answers its endpoint with: a request is considered only when it comes from
/// a connection attached to the session now holding the vault it names, and is released
/// only while that session's lifetime is live.
/// </summary>
/// <remarks>
/// <para>
/// The lifetime is read on every operation rather than remembered at attachment, so a request that
/// reaches the owner after a lock, or after a later unlock, is refused instead of being answered
/// from whatever the vault holds by then.
/// </para>
/// <para>
/// A request that was already being decided when the lock came is withdrawn by the lifetime's end
/// and answered as a lock denial. Its answer commits under the lock that ends the lifetime, so a
/// value either left before the lock or does not leave at all. A reload withdraws what is waiting the
/// same way while keeping the lifetime, and the request is answered as the vault having changed, so
/// nothing a person approved of the copy it replaced leaves from the copy it read in.
/// </para>
/// <para>
/// While another program's save waits to be reloaded, a request waits in <see cref="Line"/> until it is, then is judged from the
/// start against the reloaded vault (THREATS.md T-11).
/// </para>
/// <para>
/// An env set for <c>keypaste run --session</c> is admitted the same way and resolved under the
/// lifetime the runner attached to, never a later one, with the person asked through the owner's
/// own gate and nothing else answers it
/// (THREATS.md T-34). A request carrying the launch pass the app's own Run confirmation issued is
/// that person's answer: it is released unasked only when it is exactly the request the confirmation
/// named and the set still has the names, items and protection it showed. The app's launch
/// endpoint hands this authority nothing else, and a request it reads without a pass is refused
/// unasked.
/// </para>
/// <para>
/// An agent's <c>run</c> is refused unasked unless this computer's rules turn run on for the agent, and is
/// otherwise resolved the same way, against what the agent can see, refused when a field of its set is in a
/// Blocked category, and asked about every time as the exact program, command line, directory and variable
/// names, Allow once only, whatever any rule says (T-35). The owner runs nothing: the bridge starts the command.
/// </para>
/// <para>
/// A browser's attachment, which names the KeePassXC-Browser build its relay was started for, makes only a pairing, a pairing
/// check, a list, a release, a show, a lock, a generated password, a login's save or update and a one-time code, and no other
/// attachment makes those. Its lock is answered as
/// <c>keypaste lock</c>'s; the others are decided by the <see cref="IBrowserRequests"/> this owner was given, and refused without one.
/// </para>
/// <para>
/// Every listing, credential and run request it reads is recorded in this
/// owner's own log before it is answered, a request refused at admission, withdrawn or failed while
/// deciding included, and a release whose line cannot be written is refused (THREATS.md T-6). While
/// that log will not open, every request is refused before anybody is asked. Nothing the asker sends
/// moves that log, so a bridge configured to log elsewhere, or a program speaking the pipe directly, is
/// recorded all the same (T-14). Attaching and locking release nothing and
/// are not recorded.
/// </para>
/// <para>
/// Reaching the endpoint at all is what the operating system authenticates (THREATS.md T-10). The
/// session identifier is not a secret; it says which unlocked lifetime a request belongs to. What an
/// attaching bridge says about its client is display only (T-3).
/// </para>
/// </remarks>
public sealed partial class SessionAuthority : IApproverHandler
{
    /// <summary>Who a set released to <c>keypaste run --session</c> is listed as given to.</summary>
    public const string RunnerClient = "keypaste run";

    // Every `keypaste run` is one requester for a value: an agent's shell can start as many as it likes, with any command and folder.
    private const string _runRequester = "run";

    // What each terminal's key as a requester for a value starts with, before its shell's process and start time.
    private const string _hookRequester = "hook\0";

    private const string _lockedReason = "the vault is locked";
    private const string _unrecordedNarration = "the audit log could not be written, so nothing was sent";
    private const string _launchSpent = "the run you started in the app expired or was already used";
    private const string _protectedPressed = "a protected stage's run is asked live, so a press of Run alone does not start it";
    private const string _launchOnly = "this connection is only for a run started in the keypaste app";

    private readonly VaultIdentity _vault;
    private readonly Func<SessionLifetime?> _lifetime;
    private readonly ApproverHandler _inner;
    private readonly RequestRecorder _recorder;
    private readonly SessionEnvironments? _environments;
    private readonly SessionEditor? _editor;
    private readonly SessionSaver? _saver;
    private readonly SessionItemChanger? _changer;
    private readonly SessionValues? _values;
    private readonly IBrowserRequests? _browsers;
    private readonly Action? _lockNow;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<string, Attachment> _attached = new(StringComparer.Ordinal);
    private readonly Lock _ledgerGate = new();
    private (SessionLifetime Lifetime, ReleaseLedger Ledger)? _ledger;
    private string? _untilLockedSession;

    /// <summary>Builds the authority for one owned vault.</summary>
    /// <param name="vault">The vault this process holds.</param>
    /// <param name="lifetime">The current unlocked lifetime, or null while the vault is locked.</param>
    /// <param name="inner">What decides a request once it belongs to the current session.</param>
    /// <param name="audit">
    /// Opens the log this owner records each request it answers in, asked as each one is decided and
    /// answered, so an owner that never sees one creates no log; a null answer refuses the request
    /// before anybody is asked.
    /// </param>
    /// <param name="environments">What env sets are released with, or null to refuse every one.</param>
    /// <param name="lockNow">What <c>keypaste lock</c> runs, which must end the session for the reply to say locked; null refuses it.</param>
    /// <param name="clock">What attachments and releases are timed on; null is the system clock.</param>
    /// <param name="editor">What a terminal's edit is put to the person and made with, or null to refuse every one.</param>
    /// <param name="browsers">What decides a browser's pairing, pairing check and fill, or null to refuse every one.</param>
    /// <param name="saver">Saves a value an agent asks the person to save; null where this owner saves none.</param>
    /// <param name="changer">Makes a change to an item an agent asks the person to allow; null where this owner changes none.</param>
    /// <param name="values">Asks the person for a value nobody holds and makes what they chose; null where this owner asks for none.</param>
    public SessionAuthority(
        VaultIdentity vault,
        Func<SessionLifetime?> lifetime,
        ApproverHandler inner,
        Func<AuditLog?> audit,
        SessionEnvironments? environments = null,
        Action? lockNow = null,
        TimeProvider? clock = null,
        SessionEditor? editor = null,
        IBrowserRequests? browsers = null,
        SessionSaver? saver = null,
        SessionItemChanger? changer = null,
        SessionValues? values = null)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(lifetime);
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(audit);

        _vault = vault;
        _lifetime = lifetime;
        _inner = inner;
        _recorder = new RequestRecorder(audit, OpenVault);
        _environments = environments;
        _editor = editor;
        _saver = saver;
        _changer = changer;
        _values = values;
        _browsers = browsers;
        _lockNow = lockNow;
        _clock = clock ?? TimeProvider.System;
        Line = new WaitingToUnlock(_clock);
        _inner.UntilLockedEnding += (_, ending) => RecordEnded(ending);
    }

    /// <summary>The Always allows one agent holds until the vault locks, while a session is live.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>Its answers, none while the vault is locked.</returns>
    public IReadOnlyList<UntilLockedAnswer> UntilLockedOf(string agent) => Live() is null ? [] : _inner.UntilLockedOf(agent);

    /// <summary>Every Always allow held until the vault locks, for every agent, while a session is live.</summary>
    /// <returns>The answers, none while the vault is locked.</returns>
    public IReadOnlyList<UntilLockedAnswer> UntilLockedHeld() => Live() is null ? [] : _inner.UntilLockedHeld();

    /// <summary>Ends every Always allow one agent holds until the vault locks, as the person's End does, and records each; its saved rules stay.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>How many ended.</returns>
    public int EndUntilLocked(string agent) => _inner.EndUntilLocked(agent);

    /// <summary>Raised after an Always allow that lasts until the vault locks is held or ends, on the thread that changed it.</summary>
    public event EventHandler? UntilLockedChanged
    {
        add => _inner.UntilLockedChanged += value;
        remove => _inner.UntilLockedChanged -= value;
    }

    /// <summary>Ends an Always allow that lasts until the vault locks, as the person's Forget on the agent's page does, and records it.</summary>
    /// <param name="answer">The answer.</param>
    /// <returns>Whether it was held.</returns>
    public bool ForgetUntilLocked(UntilLockedAnswer answer) => _inner.ForgetUntilLocked(answer);

    /// <summary>Records one line for each Always allow that lasted until the vault locks and ended, naming why; it must not throw, since a lock may be what ended them.</summary>
    private void RecordEnded(UntilLockedEnding ending)
    {
        foreach (var end in ending.Ended)
        {
            var because = end.Answer.Name is { } name ? $"{ending.Because}; it answered the name {name}" : ending.Because;
            var (field, attachment) = end.Answer.Field is { IsAttachment: true } file ? (CredentialFields.Attachment, file.Name) : (end.Answer.Field.Name, null);

            try
            {
                _recorder.Recorded(RequestRecords.UntilLockedEnded(ending.ByPerson, end.Answer.Agent, end.Shown, field, end.Answer.Item, RequestRecords.Naming(attachment, because), _untilLockedSession, _vault.Key));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Unexpected?.Invoke(ex);
            }
        }
    }

    /// <summary>Told of an exception no rule expected, which the request it ended is refused for; it must not throw.</summary>
    /// <remarks>The desktop app reports it as a crash report's catch site; an owner without crash reports sets none.</remarks>
    public Action<Exception>? Unexpected { get; init; }

    /// <summary>The session a request attaching now would be answered under, or null while the vault is locked.</summary>
    /// <remarks>Read the way every request reads it, so a status built on it says what an agent would meet.</remarks>
    public string? Serving => Live()?.Id;

    /// <summary>What the current session has waiting for a person, or nothing while no session is live.</summary>
    public ApproverActivity Activity =>
        Live() is null
            ? ApproverActivity.None
            : _inner.Activity() with
            {
                WaitingRuns = _environments?.Gate.WaitingRun is { } run ? [run] : [],
                WaitingEnvs = _environments?.Gate.WaitingEnv is { } env ? [env] : [],
            };

    /// <summary>The bridges attached to the live session that said who their client is, the most recently active first.</summary>
    /// <remarks>Runners and <c>keypaste lock</c> say nothing and are not listed.</remarks>
    public IReadOnlyList<ConnectedClient> Clients
    {
        get
        {
            if (Live() is not { } lifetime)
            {
                return [];
            }

            return
            [
                .. _attached
                    .Where(pair => pair.Value.Client is not null && string.Equals(pair.Value.Session, lifetime.Id, StringComparison.Ordinal))
                    .Select(pair => new ConnectedClient(
                        pair.Key,
                        pair.Value.Client!.Name,
                        pair.Value.Client.Version,
                        pair.Value.Client.Label,
                        pair.Value.AttachedAt,
                        pair.Value.LastRequestAt) { Exposure = pair.Value.Exposure, Folder = pair.Value.Client.Folder })
                    .OrderByDescending(client => client.LastRequestAt)
                    .ThenBy(client => client.ConnectionId, StringComparer.Ordinal),
            ];
        }
    }

    /// <summary>What the live session has released, newest first; nothing while no session is live.</summary>
    public IReadOnlyList<ReleaseSeen> Released
    {
        get
        {
            lock (_ledgerGate)
            {
                return Live() is { } lifetime && _ledger is { } ledger && ReferenceEquals(ledger.Lifetime, lifetime)
                    ? ledger.Ledger.Recent()
                    : [];
            }
        }
    }

    /// <summary>Issues the pass that lets exactly one <c>keypaste run --session</c> request through as the person started it in the app: pressed, or confirmed on its card.</summary>
    /// <param name="claim">The request the app named, and the set it resolved.</param>
    /// <param name="lifetimeId">The session the run was started in.</param>
    /// <returns>The pass, or null when that session is no longer the live one or this owner takes no passes.</returns>
    /// <exception cref="ArgumentException">The claim is one <see cref="TerminalLaunch.ClaimProblem"/> refuses, or a press alone for a protected set.</exception>
    public string? IssueLaunch(LaunchClaim claim, string lifetimeId)
    {
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(lifetimeId);

        if (TerminalLaunch.ClaimProblem(claim) is { } problem)
        {
            throw new ArgumentException(problem, nameof(claim));
        }

        if (claim.Pressed && claim.Preview.RequiresLiveApproval)
        {
            throw new ArgumentException(_protectedPressed, nameof(claim));
        }

        return Live() is { } lifetime && string.Equals(lifetime.Id, lifetimeId, StringComparison.Ordinal)
            ? _environments?.Launches?.Issue(claim, lifetime.Id)
            : null;
    }

    /// <summary>
    /// Records a Run the app starts itself, on Windows and Linux, before its terminal starts, in the line a macOS
    /// Run's pass is recorded with when its window asks: the set's items, and <c>pressed</c> with the reason
    /// <c>&lt;N&gt; variable(s), pressed in the app</c>, or for a run confirmed on its card <c>prompt</c> with
    /// <c>&lt;N&gt; variable(s), confirmed in the app</c>.
    /// </summary>
    /// <param name="set">The set the app released, read again after the person pressed Run or answered its card.</param>
    /// <param name="lifetimeId">The session the run was started in.</param>
    /// <param name="pressed">Whether the press of Run was the answer, with no card shown.</param>
    /// <param name="opensTerminal">Whether the press was Open terminal, a terminal at a prompt, rather than Run.</param>
    /// <returns><see langword="true"/> once the line is written; a Run whose line is not written, from a session that has ended, or pressed for a protected set, which is asked live, starts nothing (T-6).</returns>
    public bool RecordAppRun(EnvResolved set, string lifetimeId, bool pressed, bool opensTerminal = false)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(lifetimeId);

        if (set.Outcome != EnvOutcome.Resolved
            || (pressed && set.RequiresLiveApproval)
            || Live() is not { } lifetime
            || !string.Equals(lifetime.Id, lifetimeId, StringComparison.Ordinal))
        {
            return false;
        }

        var released = new EnvReply(set, set.Refusal);
        var recorded = _recorder.Recorded(
            released,
            RequestRecords.EnvRun(set.Project, set.Profile, pressed ? AuditMethod.Pressed : AuditMethod.Prompt, released, lifetimeId, _vault.Key, confirmedInApp: true, opensTerminal));

        if (!ReferenceEquals(recorded, released))
        {
            return false;
        }

        Record(lifetime, EntriesOf(set), RunnerClient, "run --session");
        return true;
    }

    /// <summary>Forgets a pass the app could not hand to Terminal, so nothing can present it.</summary>
    /// <param name="pass">The pass <see cref="IssueLaunch"/> returned.</param>
    public void WithdrawLaunch(string pass)
    {
        ArgumentNullException.ThrowIfNull(pass);

        _environments?.Launches?.Withdraw(pass);
    }

    /// <inheritdoc/>
    public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        _attached.TryRemove(connectionId, out var earlier);

        static ValueTask<AttachReply> Answer(AttachReply reply) => ValueTask.FromResult(reply with { OwnerVersion = CoreInfo.Version });

        if (!_vault.Names(request.Vault))
        {
            return Answer(AttachReply.Refused(AuditMethod.NoSession, "the keypaste process that answered holds a different vault"));
        }

        var browser = BrowserIdentity.Of(request.Browser);

        if (request.Browser is not null && browser is null)
        {
            return Answer(AttachReply.Refused(AuditMethod.InvalidRequest, BrowserIdentity.Only));
        }

        if (Live() is not { } lifetime)
        {
            return Answer(AttachReply.Refused(AuditMethod.VaultLocked, _lockedReason));
        }

        var now = _clock.GetUtcNow();
        var attachment = new Attachment(request.Vault, lifetime.Id, request.Client, now)
        {
            LastRequestAt = now,
            Exposure = request.Exposure ?? [],
            Browser = browser,
        };

        // The relay attaches again before each of the extension's requests, so the same build on the same connection and unlock
        // keeps the pairing its check proved; anything else starts unbound.
        if (earlier is { Browser: { } was } && ReferenceEquals(was, browser) && earlier.Session == lifetime.Id && PathIdentity.SameFile(earlier.Vault, request.Vault))
        {
            attachment.Pairing = earlier.Pairing;
        }

        _attached[connectionId] = attachment;

        // A browser's attachment is told the hash its extension files this computer's pairing under.
        return Answer(AttachReply.To(lifetime.Id) with
        {
            DatabaseHash = browser is null ? null : _browsers?.DatabaseHash(),
            BrowserFeatures = browser is null || _browsers is null ? null : BrowserFeatures.All,
            Edits = TakenEdits(),
        });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A listing carries nothing of its own (T-4), so it is recorded under the client its connection
    /// attached as, and its line counts the names that cross the pipe and names each item by its ID.
    /// </remarks>
    public async ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var client = _attached.TryGetValue(connectionId, out var attachment) && attachment.Client is { } attached
            ? AuditClient.Of(AuditActor.Agent, attached.Name, attached.Version, attached.Label)
            : AuditClient.UnnamedAgent;

        NamesReply Answer(NamesReply reply) => _recorder.Recorded(
            reply,
            reply.VaultUnlocked
                ? RequestRecords.Listed(client, reply.Names, request.Exposure, reply.Session, VaultNamed(request.Vault), request.Locates)
                : RequestRecords.Listing(
                    client,
                    AuditDecision.Denied,
                    reply.Refusal ?? AuditMethod.VaultLocked,
                    reply.Reason,
                    request.Exposure,
                    reply.Session,
                    VaultNamed(request.Vault)));

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(new NamesReply(false, [], refusal.Reason, true) { Refusal = refusal.Method });
        }

        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Ended);
        static NamesReply Refused(AuditMethod method, string reason) => new(false, [], reason, true) { Refusal = method };

        ValueTask<NamesReply> Judge() => Decided(token => _inner.ListAsync(request, connectionId, token), lifetime, Refused, lifetime.Ended, withdrawn.Token);

        var reply = request.Waits
            ? await JudgedAsync(
                Requester.Agent(attachment?.Client?.Label, attachment?.Client?.Name),
                lifetime,
                Refused,
                judged => judged.Refusal == AuditMethod.VaultChanged,
                Judge,
                cancellationToken).ConfigureAwait(false)
            : await Judge().ConfigureAwait(false);

        if (!lifetime.TryCommit())
        {
            reply = new NamesReply(false, [], _lockedReason, true) { Refusal = AuditMethod.VaultLocked };
        }

        return Answer(ApproverProtocol.Fitted(reply with { Session = request.Session, Recorded = true }));
    }

    /// <inheritdoc/>
    /// <remarks>Recorded as a listing is, under the client its connection attached as, with what the agent searched for and how many items the reply names.</remarks>
    public async ValueTask<FindReply> FindAsync(FindRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var client = _attached.TryGetValue(connectionId, out var attachment) && attachment.Client is { } attached
            ? AuditClient.Of(AuditActor.Agent, attached.Name, attached.Version, attached.Label)
            : AuditClient.UnnamedAgent;
        var searched = AuditRequest.CurrentOrNew;

        FindReply Answer(FindReply reply)
        {
            var record = (reply.VaultUnlocked
                ? RequestRecords.Found(client, request.Query, reply.Found, request.Exposure, reply.Session, VaultNamed(request.Vault))
                : RequestRecords.Finding(
                    client,
                    request.Query,
                    AuditDecision.Denied,
                    reply.Refusal ?? AuditMethod.VaultLocked,
                    reply.Reason,
                    request.Exposure,
                    reply.Session,
                    VaultNamed(request.Vault))) with
            {
                Request = searched,
            };
            var recorded = _recorder.Recorded(reply, record);

            Await(recorded, record);
            return recorded;
        }

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(new FindReply(false, [], refusal.Reason, true) { Refusal = refusal.Method });
        }

        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Ended);
        static FindReply Refused(AuditMethod method, string reason) => new(false, [], reason, true) { Refusal = method };

        ValueTask<FindReply> Judge() => Decided(token => _inner.FindAsync(request, connectionId, token), lifetime, Refused, lifetime.Ended, withdrawn.Token);

        var reply = request.Waits
            ? await JudgedAsync(
                Requester.Agent(attachment?.Client?.Label, attachment?.Client?.Name),
                lifetime,
                Refused,
                judged => judged.Refusal == AuditMethod.VaultChanged,
                Judge,
                cancellationToken).ConfigureAwait(false)
            : await Judge().ConfigureAwait(false);

        if (!lifetime.TryCommit())
        {
            reply = new FindReply(false, [], _lockedReason, true) { Refusal = AuditMethod.VaultLocked };
        }

        return Answer(ApproverProtocol.Fitted(reply with { Session = request.Session, Request = request.Confirms ? searched : null, Recorded = true }));
    }

    /// <inheritdoc/>
    public async ValueTask<CredentialReply> RequestAsync(
        CredentialRequest request,
        string connectionId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return await RequestThroughAsync(request, connectionId, token => _inner.RequestAsync(request, connectionId, token), waits: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Admits, decides, commits and records a request for one field as <see cref="RequestAsync"/> does, with <paramref name="decide"/>
    /// deciding it: the owner's handler asking under the rules, or releasing a field the person already chose in a value prompt.
    /// <paramref name="waits"/> is false for a field found while deciding another request, which is judged again whole or not at all.
    /// </summary>
    private async ValueTask<CredentialReply> RequestThroughAsync(
        CredentialRequest request,
        string connectionId,
        Func<CancellationToken, ValueTask<CredentialReply>> decide,
        bool waits,
        CancellationToken cancellationToken)
    {
        CredentialReply Answer(CredentialReply reply) => _recorder.Recorded(
            reply,
            RequestRecords.Credential(
                AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel),
                request.Entry,
                request.Field,
                request.Reason,
                reply.Decision,
                reply.Method,
                RequestRecords.Naming(request.Attachment, reply.Reason),
                reply.Entry,
                request.Exposure,
                reply.Session,
                VaultNamed(request.Vault),
                reply.Item,
                reply.Typed) with
            {
                Decided = reply.Decided,
            });

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(CredentialRefused(refusal.Method, refusal.Reason));
        }

        _untilLockedSession = lifetime.Id;
        _inner.ServeUntilLocked(lifetime);

        var client = ConnectedClient.Named(request.ClientLabel, request.ClientName);

        async ValueTask<CredentialReply> Judge()
        {
            var waiting = lifetime.Waiting;
            using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
            Withdrawals.AddOwner(waiting);

            var reply = await Decided(
                decide,
                lifetime,
                CredentialRefused,
                waiting,
                withdrawn.Token).ConfigureAwait(false);

            if (!lifetime.TryCommitAfter(waiting) && (reply.Decision == AuditDecision.Granted || reply.Method == AuditMethod.Cancelled))
            {
                // The released string is dropped here, never sent: the lock or the reload came before the release.
                var (method, reason) = WithdrawnBy(lifetime, reply.Decision == AuditDecision.Granted ? "this was released" : "anybody answered");
                reply = CredentialRefused(method, reason) with { Entry = reply.Entry, Item = reply.Item };
            }

            return reply;
        }

        var judged = waits
            ? await JudgedAsync(new Requester(UnlockWaitKind.Agent, client), lifetime, CredentialRefused, reply => reply.Method == AuditMethod.VaultChanged, Judge, cancellationToken).ConfigureAwait(false)
            : await Judge().ConfigureAwait(false);
        var delivered = Deliverable(judged with { Session = request.Session });
        var answered = Answer(delivered);

        if (answered is { Decision: AuditDecision.Granted, Entry: { } entry })
        {
            Record(lifetime, [entry], client, AuditLog.Wire(answered.Method), answered.Item);
        }
        else if (delivered.Decision == AuditDecision.Granted)
        {
            _environments?.Narrate?.Invoke($"refused {delivered.Entry} for {client}: {_unrecordedNarration}");
        }

        return answered;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Admitted, decided, committed and recorded as <see cref="RequestAsync"/> is: a released set is one line per field, written together
    /// under one random set id before the reply, and a set any of whose lines cannot be written is refused whole; a refused set is one line.
    /// </remarks>
    public async ValueTask<SetReply> RequestSetAsync(SetRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var set = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var auditClient = AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel);

        SetReply Answer(SetReply reply) => _recorder.Recorded(
            reply,
            reply.Decision == AuditDecision.Granted
                ? RequestRecords.SetReleased(auditClient, set, request.Items, request.Reason, reply.Fields, reply.Reason, request.Exposure, reply.Session, VaultNamed(request.Vault))
                : [RequestRecords.SetRefused(auditClient, set, request.Items, request.Reason, reply.Method, reply.Reason, reply.Entries, request.Exposure, reply.Session, VaultNamed(request.Vault)) with { Items = reply.Items, Decided = reply.Decided }]);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(SetRefused(refusal.Method, refusal.Reason, []));
        }

        async ValueTask<SetReply> Judge()
        {
            var waiting = lifetime.Waiting;
            using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
            Withdrawals.AddOwner(waiting);

            var judged = await Decided(
                token => _inner.RequestSetAsync(request, connectionId, token),
                lifetime,
                (method, reason) => SetRefused(method, reason, []),
                waiting,
                withdrawn.Token).ConfigureAwait(false);

            if (!lifetime.TryCommitAfter(waiting) && (judged.Decision == AuditDecision.Granted || judged.Method == AuditMethod.Cancelled))
            {
                // The released strings are dropped here, never sent: the lock or the reload came before the release.
                var (method, reason) = WithdrawnBy(lifetime, judged.Decision == AuditDecision.Granted ? "this was released" : "anybody answered");
                judged = SetRefused(method, reason, judged.Entries) with { Items = judged.Items };
            }

            return judged;
        }

        var reply = await JudgedAsync(
            Requester.Agent(request.ClientLabel, request.ClientName),
            lifetime,
            (method, reason) => SetRefused(method, reason, []),
            judged => judged.Method == AuditMethod.VaultChanged,
            Judge,
            cancellationToken).ConfigureAwait(false);

        reply = reply with { Session = request.Session };

        if (reply.Decision == AuditDecision.Granted && !ApproverProtocol.Fits(reply with { Recorded = true }))
        {
            reply = SetRefused(AuditMethod.Undeliverable, ApproverProtocol.UndeliverableReason(reply.Method), reply.Entries) with { Items = reply.Items, Session = request.Session };
        }

        var answered = Answer(reply);
        var client = ConnectedClient.Named(request.ClientLabel, request.ClientName);

        if (answered.Decision == AuditDecision.Granted)
        {
            foreach (var field in answered.Fields)
            {
                Record(lifetime, [field.Entry], client, AuditLog.Wire(answered.Method), field.Item);
            }
        }
        else if (reply.Decision == AuditDecision.Granted)
        {
            _environments?.Narrate?.Invoke($"refused a set for {client}: {_unrecordedNarration}");
        }

        return answered;
    }

    private static SetReply SetRefused(AuditMethod method, string reason, IReadOnlyList<string> entries) => new()
    {
        Decision = AuditDecision.Denied,
        Method = method,
        Reason = reason,
        Entries = entries,
    };

    /// <inheritdoc/>
    /// <remarks>
    /// Recorded under <c>keypaste agents</c>, naming the agent, or Every agent. A terminal proves no person agreed, so a change that
    /// would loosen what an agent gets (<see cref="AgentRules.LoosenedBy(RulesChangeKind, string, string)"/>), such as a run turned on, a Block made Ask, or removing an
    /// agent whose own rules are stricter than Every agent's, is put to the person first, listing what loosens, as a terminal's edit
    /// is; a refusal changes nothing and is recorded. One that narrows or changes nothing is made unasked, and a set or a forget that
    /// would release more unasked is refused. What it writes is sealed with the vault's key.
    /// </remarks>
    public async ValueTask<RulesChangeReply> ChangeRulesAsync(RulesChangeRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return new RulesChangeReply(false, refusal.Reason);
        }

        var agent = request.IsEveryAgent ? EveryAgent : request.Agent;
        IReadOnlyList<string> Loosened(AgentRules rules) => rules.LoosenedBy(request.Change, request.Agent, request.Target);
        IReadOnlyList<string> loosened = _inner.TryRules(out var held, out _) ? Loosened(held) : [];

        var prompt = loosened.Count == 0
            ? null
            : new TerminalEditPrompt
            {
                Command = request.Change switch
                {
                    RulesChangeKind.EveryRunOn => $"{RequestRecords.RulesClient} set --every --run on",
                    RulesChangeKind.RunOn => $"{RequestRecords.RulesClient} set --run on",
                    RulesChangeKind.Set => $"{RequestRecords.RulesClient} set {request.Target}",
                    _ => $"{RequestRecords.RulesClient} rm",
                },
                Item = request.IsEveryAgent ? "Every agent" : EntryNameSanitizer.Sanitize(request.Agent, AgentNames.MaximumLength).Text,
                Changes = request.Change == RulesChangeKind.Remove ? [.. loosened, "it follows Every agent's rules again"] : loosened,
            };

        if (prompt is not null && await ConfirmAsync(prompt, lifetime, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return RulesRefused(agent, refused.Method, refused.Reason, lifetime);
        }

        Func<AgentRules, AgentRules> change = request.Change switch
        {
            RulesChangeKind.RunOn => rules => rules.WithRun(request.Agent, run: true),
            RulesChangeKind.RunOff => rules => rules.WithRun(request.Agent, run: false),
            RulesChangeKind.EveryRunOn => rules => rules with { EveryAgentRuns = true },
            RulesChangeKind.EveryRunOff => rules => rules with { EveryAgentRuns = false },
            RulesChangeKind.Set => rules => AgentRuleTarget.Apply(rules, request.Agent, request.Target),
            RulesChangeKind.Forget => rules => rules.ForgettingKey(request.Agent, request.Target),
            _ => rules => rules.Without(request.Agent),
        };

        return ChangeRules(
            agent,
            rules => Loosened(rules).SequenceEqual(loosened, StringComparer.Ordinal)
                ? change(rules)
                : throw new ArgumentException("the rules changed while this was waiting, so it would loosen something other than what was shown; run this again"),
            AuditActor.Terminal,
            RequestRecords.RulesClient,
            prompt is null ? AuditMethod.RulesChanged : AuditMethod.Prompt,
            out _);
    }

    /// <summary>What a change to Every agent's rules is recorded as being about, as the app records it.</summary>
    public const string EveryAgent = "every agent";

    /// <summary>Asks the person to allow a terminal's change to the rules that gives agents more, as a terminal's edit is asked; null once they allowed it, else why not.</summary>
    private async ValueTask<(AuditMethod Method, string Reason)?> ConfirmAsync(TerminalEditPrompt prompt, SessionLifetime lifetime, CancellationToken cancellationToken)
    {
        if (_editor is null)
        {
            return (AuditMethod.NoSession, IApproverHandler.TakesNoTerminalEdits);
        }

        if (!_recorder.Opens)
        {
            return (AuditMethod.Failed, RequestRecorder.Unopened);
        }

        var waiting = lifetime.Waiting;
        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
        Withdrawals.AddOwner(waiting);

        (bool Allowed, AuditMethod Method, string Reason) answer;

        try
        {
            answer = await _editor.ConfirmAsync(prompt, withdrawn.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            answer = (false, AuditMethod.Cancelled, "the request was withdrawn before it was answered");
        }

        if (!lifetime.IsLive || waiting.IsCancellationRequested)
        {
            return WithdrawnBy(lifetime, "this was answered");
        }

        return answer.Allowed ? null : (answer.Method, answer.Reason);
    }

    /// <summary>Records a change to the agent rules that was not made, and says so.</summary>
    private RulesChangeReply RulesRefused(string agent, AuditMethod method, string reason, SessionLifetime lifetime)
    {
        var said = $"not changed: {reason}";
        var recorded = _recorder.Recorded(RequestRecords.AccessChange(
            AuditClient.Of(AuditActor.Terminal, RequestRecords.RulesClient, CoreInfo.Version, null),
            agent,
            string.Empty,
            AuditDecision.Denied,
            method,
            said,
            lifetime.Id,
            _vault.Key));

        return new RulesChangeReply(false, said) { Recorded = recorded, Refusal = method };
    }

    /// <summary>Changes this computer's agent rules for the person at this owner, sealing them, and records it on its own line.</summary>
    /// <param name="agent">The agent the change is about, for its line.</param>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="surface">What the line records the change as made by.</param>
    /// <param name="said">What became of it, in keypaste's words.</param>
    /// <returns>The reply, saying whether it was recorded.</returns>
    public RulesChangeReply ChangeRules(string agent, Func<AgentRules, AgentRules> change, string surface, out string said) =>
        ChangeRules(agent, change, AuditActor.Person, surface, AuditMethod.RulesChanged, out said);

    /// <summary>Changes the rules as <see cref="ChangeRules(string, Func{AgentRules, AgentRules}, string, out string)"/> does, recording a change made with the method given.</summary>
    /// <param name="agent">The agent the change is about, for its line.</param>
    /// <param name="change">The new rules from those that hold now.</param>
    /// <param name="actor">Whether the person made it in the app or a terminal asked for it.</param>
    /// <param name="surface">What the line records the change as made by.</param>
    /// <param name="granted"><see cref="AuditMethod.Prompt"/> once the person allowed it here, else <see cref="AuditMethod.RulesChanged"/>.</param>
    /// <param name="said">What became of it, in keypaste's words.</param>
    /// <returns>The reply, saying whether it was recorded.</returns>
    private RulesChangeReply ChangeRules(string agent, Func<AgentRules, AgentRules> change, AuditActor actor, string surface, AuditMethod granted, out string said)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(surface);

        var lifetime = Live();
        var changed = false;

        if (lifetime is null)
        {
            said = _lockedReason;
        }
        else
        {
            try
            {
                changed = _inner.TryChangeRules(change, agent, out said);
            }
            catch (ArgumentException refused)
            {
                said = refused.Message;
            }
        }

        said = changed ? "changed and sealed on this computer" : $"not changed: {said}";
        var recorded = _recorder.Recorded(RequestRecords.AccessChange(
            AuditClient.Of(actor, surface, CoreInfo.Version, null),
            agent,
            string.Empty,
            changed ? AuditDecision.Granted : AuditDecision.Denied,
            changed ? granted : lifetime is null ? AuditMethod.VaultLocked : AuditMethod.Failed,
            said,
            lifetime?.Id,
            _vault.Key));

        return new RulesChangeReply(changed, said) { Recorded = recorded };
    }

    /// <summary>An item a remembered answer names, as every prompt shows it, or null when no live item has that UUID.</summary>
    /// <param name="item">The UUID as hex.</param>
    /// <returns>The item's name now.</returns>
    public string? ItemShown(string item) => _inner.ItemShown(item);

    /// <summary>What the items and projects that activity lines hold by ID are called in this vault now.</summary>
    /// <param name="lines">The lines.</param>
    /// <returns>The names; none while the vault is locked.</returns>
    /// <remarks>The vault names an item only by its upper-case ID.</remarks>
    public AuditNames NamesNow(IEnumerable<AuditEntry> lines)
    {
        try
        {
            return OpenVault() is { } vault ? AuditNames.Read(lines, _vault.Key, item => _inner.ItemShown(InvariantUpper.Of(item)), place => place.NamedIn(vault)) : AuditNames.None;
        }
        catch (ObjectDisposedException)
        {
            // The vault locked meanwhile.
            return AuditNames.None;
        }
    }

    private Vault? OpenVault() => Live() is { } live ? _environments?.VaultFor(live) : null;

    /// <summary>The rules this owner decides by now, and why the file's are ignored when they are.</summary>
    /// <param name="rules">The rules, when they could be read.</param>
    /// <param name="ignored">Why the file's rules are ignored and the defaults hold, or null.</param>
    /// <returns>False when the file holds what keypaste cannot read.</returns>
    public bool TryRules([NotNullWhen(true)] out AgentRules? rules, out string? ignored)
    {
        var read = _inner.TryRules(out rules, out _);
        ignored = _inner.RulesIgnored;
        return read;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Recorded under the command that asked, <c>keypaste &lt;verb&gt;</c>, naming only what the terminal
    /// typed. The log is asked for before anything is decided, so an edit is never put to the person while
    /// its line could not follow, and the question is withdrawn by a lock as a credential request's is. An
    /// edit's line is written before the vault is saved, and a save that then fails writes a second line saying it was not made.
    /// </remarks>
    public async ValueTask<EditReply> EditAsync(EditRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);
        using var file = JoinFile(ref request, connectionId);

        var client = AuditClient.Of(AuditActor.Terminal, $"keypaste {request.Edit.Verb}", CoreInfo.Version, null);

        AuditRecord LineOf(EditReply reply) =>
            RequestRecords.Edit(client, request.Edit, reply.Decision, reply.Method, request.Session, VaultNamed(request.Vault), reply.Done?.Outcome == EditOutcome.Created);

        EditReply Answer(EditReply reply) => reply.Recorded ? reply : _recorder.Recorded(reply, LineOf(reply));

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(new EditReply(AuditDecision.Denied, refusal.Method, refusal.Reason));
        }

        if (_editor is null)
        {
            return Answer(new EditReply(AuditDecision.Denied, AuditMethod.NoSession, IApproverHandler.TakesNoTerminalEdits));
        }

        var asked = request;

        async ValueTask<EditReply> Judge()
        {
            var waiting = lifetime.Waiting;
            using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
            Withdrawals.AddOwner(waiting);
            string? folderProject = null;

            var request = asked;

            // A folder's file chooses the project only once its seal and the folder's Yes hold, as for a run, and only in the vault the edit asked.
            if (request is { Folder: { } folder, SealedFile: { } sealedBytes })
            {
                var fileProject = Projects.SealedEnvFile.TryRead(sealedBytes, out var frame, out _) == Projects.SealedEnvFileRead.Read ? frame!.ProjectId : string.Empty;
                var admission = await AdmitFolderAsync(
                    lifetime, folder, sealedBytes, fileProject, request.Edit.StageNamed ?? EnvProfileNames.Default, RequesterIdentity.Current($"keypaste {request.Edit.Verb}"), withdrawn.Token).ConfigureAwait(false);

                if (admission.File is null)
                {
                    return new EditReply(AuditDecision.Denied, admission.Method, admission.Refusal);
                }

                if (admission.ReleasedFrom is { } other)
                {
                    return new EditReply(
                        AuditDecision.Denied,
                        AuditMethod.OutOfScope,
                        $"this folder's project is in {ShownLine(other.Name)}, not in the vault this change was asked of; name that vault with --vault");
                }

                folderProject = admission.Project;
                request = request with { Edit = request.Edit.ForProject(admission.Project) };
            }

            var decided = await Decided(
                token => request.Edit is RevokeShare or CreateShare
                    ? Shares is { } shares
                        ? _editor.ShareAsync(request, lifetime, shares, made => _recorder.Recorded(LineOf(made)), waiting, cancellationToken, token)
                        : ValueTask.FromResult(new EditReply(AuditDecision.Denied, AuditMethod.NoSession, TakesNoShareRevokes))
                    : _editor.DecideAsync(request, lifetime, made => _recorder.Recorded(LineOf(made)), waiting, token),
                lifetime,
                (method, reason) => new EditReply(AuditDecision.Denied, method, reason),
                waiting,
                withdrawn.Token).ConfigureAwait(false);

            return folderProject is not null && decided.Done is { } done ? decided with { Done = done with { Project = folderProject } } : decided;
        }

        var answered = Answer(await JudgedAsync(
            Requester.Terminal,
            lifetime,
            (method, reason) => new EditReply(AuditDecision.Denied, method, reason),
            reply => reply is { Method: AuditMethod.VaultChanged, Recorded: false },
            Judge,
            cancellationToken).ConfigureAwait(false));
        AwaitReceipt(connectionId, request, answered);
        return answered;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Admitted as a terminal's edit is and answered without asking anybody, since it tells only whether a path the terminal
    /// typed names an item, which an edit's own refusal would tell it too. Recorded as every request is, before the reply; an
    /// answer whose line cannot be written is not given.
    /// </remarks>
    public async ValueTask<ItemExistsReply> ItemExistsAsync(ItemExistsRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var reply = !TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal)
            ? new ItemExistsReply(null, refusal.Method, refusal.Reason)
            : _editor is null
                ? new ItemExistsReply(null, AuditMethod.NoSession, IApproverHandler.TakesNoTerminalEdits)
                : await JudgedAsync(
                    Requester.Terminal,
                    lifetime,
                    (method, reason) => new ItemExistsReply(null, method, reason),
                    _ => false,
                    () => ValueTask.FromResult(_editor.Exists(request.Name, lifetime)),
                    cancellationToken).ConfigureAwait(false);

        var line = RequestRecords.ItemLookup(AuditClient.Of(AuditActor.Terminal, "keypaste", CoreInfo.Version, null), request.Name, reply, request.Session, VaultNamed(request.Vault));

        return _recorder.Recorded(reply, line);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Recorded under the client that asked, naming the place and never the value, as every agent request is. A save's line is
    /// written before the vault is saved, and a save that then fails writes a second line saying it was not made.
    /// </remarks>
    public async ValueTask<SaveReply> SaveAsync(SaveRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var client = AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel);
        var asked = AuditRequest.CurrentOrNew;

        AuditRecord LineOf(SaveReply reply) =>
            NamingItem(RequestRecords.Save(client, request, reply.Decision, reply.Method, reply.Reason, request.Session, VaultNamed(request.Vault)), reply.Item) with { Request = asked };

        SaveReply Answer(SaveReply reply) => reply.Recorded ? reply : _recorder.Recorded(reply, LineOf(reply));

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(new SaveReply(AuditDecision.Denied, refusal.Method, refusal.Reason));
        }

        if (_saver is null)
        {
            return Answer(new SaveReply(AuditDecision.Denied, AuditMethod.NoSession, "this keypaste process does not save values agents ask for"));
        }

        static SaveReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);

        async ValueTask<SaveReply> Judge()
        {
            var waiting = lifetime.Waiting;
            using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
            Withdrawals.AddOwner(waiting);

            return await Decided(
                token => _saver.DecideAsync(request, connectionId, lifetime, made => _recorder.Recorded(LineOf(made)), waiting, token),
                lifetime,
                Refused,
                waiting,
                withdrawn.Token).ConfigureAwait(false);
        }

        var decided = await JudgedAsync(
            Requester.Agent(request.ClientLabel, request.ClientName),
            lifetime,
            Refused,
            reply => reply is { Method: AuditMethod.VaultChanged, Recorded: false },
            Judge,
            cancellationToken).ConfigureAwait(false);

        return Answer(decided with { Session = lifetime.Id });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Recorded under the client that asked, naming the item and the change, as every agent request is. The log is asked for
    /// before anything is decided, as a save's is, so a change is never put to the person while its line could not follow. A
    /// change's line is written before the vault is saved, and a save that then fails writes a second line saying it was not made.
    /// A tag change refused because the item's tag changed in the last minute is recorded once in that minute, so refusals cannot fill the log.
    /// </remarks>
    public async ValueTask<ItemChangeReply> ChangeItemAsync(ItemChangeRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var client = AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel);
        var asked = AuditRequest.CurrentOrNew;

        AuditRecord LineOf(SessionItemChanger.Decided decided) =>
            RequestRecords.ItemChange(client, request, decided.Reply.Decision, decided.Reply.Method, decided.Reply.Reason, decided.Resolved, decided.Item, request.Session, VaultNamed(request.Vault)) with { Request = asked };

        ItemChangeReply Answer(SessionItemChanger.Decided decided) =>
            decided.Recorded ? decided.Reply with { Recorded = true }
            : decided.Unrecorded ? decided.Reply
            : _recorder.Recorded(decided.Reply, LineOf(decided));

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(new(new ItemChangeReply(AuditDecision.Denied, refusal.Method, refusal.Reason)));
        }

        if (_changer is null)
        {
            return Answer(new(new ItemChangeReply(AuditDecision.Denied, AuditMethod.NoSession, "this keypaste process does not change items agents ask about")));
        }

        static SessionItemChanger.Decided Refused(AuditMethod method, string reason) => new(new ItemChangeReply(AuditDecision.Denied, method, reason));

        async ValueTask<SessionItemChanger.Decided> Judge()
        {
            var waiting = lifetime.Waiting;
            using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
            Withdrawals.AddOwner(waiting);

            return await Decided(
                token => _changer.DecideAsync(request, connectionId, lifetime, made => _recorder.Recorded(LineOf(made)), waiting, token),
                lifetime,
                Refused,
                waiting,
                withdrawn.Token).ConfigureAwait(false);
        }

        var decided = await JudgedAsync(
            Requester.Agent(request.ClientLabel, request.ClientName),
            lifetime,
            Refused,
            judged => judged is { Reply.Method: AuditMethod.VaultChanged, Recorded: false },
            Judge,
            cancellationToken).ConfigureAwait(false);

        return Answer(decided with { Reply = decided.Reply with { Session = lifetime.Id } });
    }

    /// <summary>
    /// Merges another program's save with the open vault for this owner: withdraws every
    /// request waiting on a person, merges and saves, puts the merged copy in place in the same session, and records a merge it saved.
    /// </summary>
    /// <param name="open">The vault the live session serves, whose file another program saved.</param>
    /// <param name="swap">
    /// Puts the merged copy in place of <paramref name="open"/> in the same session, and answers false when the session locked or moved
    /// on meanwhile; the caller holds its edit gate across this call and owns a copy it puts in place.
    /// </param>
    /// <param name="surface">The owner, as the merge's line records it, such as <c>keypaste app</c>.</param>
    /// <returns>What became of the merge; after a refusal requests go on waiting for a reload, the open copy still differing from its file.</returns>
    /// <remarks>
    /// Requests wait from the detection to the merged copy, because the open copy no longer matches its file. The
    /// withdrawal at the start answers each request waiting on a person as
    /// the vault having been merged; afterwards a request is answered from the merged copy and asked again unless its rule is Allow. A merge
    /// the owner saved is recorded on one line naming items and agents, never a value; one that took nothing writes none.
    /// </remarks>
    public VaultMergeSave Merge(Vault open, Func<Vault, bool> swap, string surface) =>
        Merge(open, swap, surface, vault => vault.MergeAnotherSave());

    /// <summary><see cref="Merge(Vault, Func{Vault, bool}, string)"/> with the merge given, so a test can act inside it.</summary>
    internal VaultMergeSave Merge(Vault open, Func<Vault, bool> swap, string surface, Func<Vault, VaultMergeSave> merge)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(swap);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(merge);

        if (Live() is not { } lifetime)
        {
            return new VaultMergeSave(VaultMergeSaveOutcome.Locked, "The vault is locked.");
        }

        _unmerged = null;
        lifetime.Withdraw(SessionWithdrawal.Merge);

        VaultMergeSave merged;

        try
        {
            merged = merge(open);
        }
        catch (ObjectDisposedException) when (!lifetime.IsLive)
        {
            return new VaultMergeSave(VaultMergeSaveOutcome.Locked, "The vault was locked during the merge.");
        }

        if (merged.Outcome is not (VaultMergeSaveOutcome.Saved or VaultMergeSaveOutcome.Updated or VaultMergeSaveOutcome.Unchanged or VaultMergeSaveOutcome.Locked))
        {
            _unmerged = open;
        }

        if (merged is { Outcome: VaultMergeSaveOutcome.Saved, Report: { } report })
        {
            var line = RequestRecords.Merge(AuditClient.Of(AuditActor.Keypaste, surface, CoreInfo.Version, null), report, lifetime.Id, _vault.Key);
            merged = merged with { Recorded = _recorder.Recorded(line) };
        }

        if (merged.Copy is { } copy && !(ReferenceEquals(Live(), lifetime) && swap(copy)))
        {
            copy.Dispose();
            merged = merged with { Outcome = VaultMergeSaveOutcome.Locked, Reason = "The vault was locked before the merged copy was in place.", Copy = null };
        }

        return merged;
    }

    /// <inheritdoc/>
    public ValueTask<EnvReply> ReleaseEnvAsync(EnvRequest request, string connectionId, CancellationToken cancellationToken) =>
        ReleaseSetAsync(request, connectionId, launchOnly: false, cancellationToken);

    /// <summary>Decides one env request read on the app's launch endpoint, which only a run carrying a launch pass uses.</summary>
    /// <param name="request">The project, and the command and directory the runner will start it in.</param>
    /// <param name="connectionId">Who is asking.</param>
    /// <param name="cancellationToken">Cancelled when the connection goes away.</param>
    /// <returns>For a request carrying a pass, what <see cref="ReleaseEnvAsync"/> answers it; for one without, a refusal given unasked and recorded.</returns>
    public ValueTask<EnvReply> ReleaseLaunchAsync(EnvRequest request, string connectionId, CancellationToken cancellationToken) =>
        ReleaseSetAsync(request, connectionId, launchOnly: true, cancellationToken);

    private async ValueTask<EnvReply> ReleaseSetAsync(EnvRequest request, string connectionId, bool launchOnly, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var admitted, out var refusal))
        {
            var unadmitted = Refused(request.Project, request.Profile, refusal);
            return _recorder.Recorded(
                unadmitted,
                RequestRecords.EnvRun(request.Project, request.Profile, refusal.Method, unadmitted, session: null, VaultNamed(request.Vault)));
        }

        string? releasedFrom = null;
        Action? remember = null;
        (AuditMethod, EnvReply, LaunchClaim?) Unanswered(AuditMethod how, string reason) =>
            (how, Refused(request.Project, request.Profile, OutcomeOf(how), reason), null);

        // A vault named by a judgement before a reload released nothing, so the line names only the last one's.
        ValueTask<(AuditMethod, EnvReply, LaunchClaim?)> Judge()
        {
            releasedFrom = null;
            remember = null;
            return Decided(
                token => DecideEnvAsync(request, admitted, launchOnly, key => releasedFrom = key, keep => remember = keep, token),
                admitted,
                Unanswered,
                CancellationToken.None,
                cancellationToken);
        }

        // A launch pass is spent once the run is judged, so a run that carried one is judged once.
        var (method, decided, launch) = await JudgedAsync(
            Requester.Terminal,
            admitted,
            Unanswered,
            judged => judged is (AuditMethod.VaultChanged, _, null),
            Judge,
            cancellationToken,
            SourceOf(request.SealedFile, admitted)).ConfigureAwait(false);

        // As the shell's load says it, so the terminal tells a person's Deny from a failure.
        if (decided.Set.Outcome != EnvOutcome.Resolved)
        {
            decided = decided with { Refusal = method };
        }

        var reply = _recorder.Recorded(
            decided,
            RequestRecords.EnvRun(request.Project, request.Profile, method, decided, request.Session, _vault.Key, confirmedInApp: launch is not null, opensTerminal: launch?.OpensTerminal == true, releasedFrom));

        if (reply.Set.Outcome == EnvOutcome.Resolved)
        {
            Record(admitted, EntriesOf(reply.Set), RunnerClient, "run --session");
            remember?.Invoke();
        }

        return reply;
    }

    private async ValueTask<(AuditMethod Method, EnvReply Reply, LaunchClaim? Launch)> DecideEnvAsync(
        EnvRequest request,
        SessionLifetime admitted,
        bool launchOnly,
        Action<string> releasedFrom,
        Action<Action> remember,
        CancellationToken cancellationToken)
    {
        if (launchOnly && request.Launch is null)
        {
            return (AuditMethod.InvalidRequest, Refused(request.Project, request.Profile, EnvOutcome.Unauthorized, _launchOnly), null);
        }

        if (_environments is not { } environments)
        {
            return (
                AuditMethod.NoSession,
                Refused(request.Project, request.Profile, EnvOutcome.NoSession, "the keypaste app with this vault open does not release a project's variables"),
                null);
        }

        LaunchClaim? launch = null;

        // Spent on its first admitted presentation, before anything else is checked, so no pass is tried twice.
        if (request.Launch is { } pass && environments.Launches?.TryTake(pass, admitted.Id, out launch) != true)
        {
            return (AuditMethod.InvalidRequest, Refused(request.Project, request.Profile, EnvOutcome.Unauthorized, _launchSpent), null);
        }

        // A request carrying a pass is never shown on a prompt, and Claims holds its command to the one IssueLaunch bounded.
        if (EnvRequestRules.Problem(request.Project, request.Command, request.Directory, boundCommandLine: launch is null) is { } problem)
        {
            return (AuditMethod.InvalidRequest, Refused(request.Project, request.Profile, EnvOutcome.Invalid, problem), launch);
        }

        if (!EnvProfileNames.IsValid(request.Profile, out var invalid))
        {
            return (AuditMethod.InvalidRequest, Refused(request.Project, request.Profile, EnvOutcome.Invalid, invalid), launch);
        }

        foreach (var key in request.Keys ?? [])
        {
            if (!EnvConvention.IsValidKey(key, out invalid))
            {
                return (AuditMethod.InvalidRequest, Refused(request.Project, request.Profile, EnvOutcome.Invalid, invalid), launch);
            }
        }

        if (launch is not null && !Claims(launch, request))
        {
            return (AuditMethod.InvalidRequest, Refused(request.Project, request.Profile, EnvOutcome.Unauthorized, _launchSpent), launch);
        }

        // A folder's file is verified and its folder allowed before the set is read; it carries nothing else that chooses a set.
        Projects.VerifiedEnvFile? folderFile = null;
        ReleasingVault? releasingVault = null;
        Func<SessionLifetime, Vault?> source = environments.VaultFor;
        var folders = environments.Folders;

        if (request.SealedFile is { } sealedBytes)
        {
            if (launch is not null || request.Keys is not null || request.FileLines is not null || request.Folder is not { } folder)
            {
                return (AuditMethod.InvalidRequest, Refused(request.Project, request.Profile, EnvOutcome.Invalid, "a folder's file is sent with nothing else that names a set"), launch);
            }

            var admission = await AdmitFolderAsync(admitted, folder, sealedBytes, request.Project, request.Profile, RequesterIdentity.Current(EnvReleasePrompt.RunnerName), cancellationToken).ConfigureAwait(false);

            if (admission is not { File: { } admittedFile, Source: { } admittedSource })
            {
                return (admission.Method, Refused(request.Project, request.Profile, admission.Outcome, admission.Refusal), launch);
            }

            folderFile = admittedFile;
            source = admittedSource;
            folders = admission.Folders;
            releasingVault = admission.ReleasedFrom;

            if (releasingVault is not null)
            {
                releasedFrom(releasingVault.Key);
            }
        }

        var requestLines = request.FileLines ?? folderFile?.ShownLines;
        var typedCount = 0;
        IReadOnlyList<EnvVariable> typed = [];

        // Every run is a new connection, so the cooldown names the request and not the connection:
        // a loop that asks again after a refusal is refused without a second prompt (T-11).
        var cooldownKey = string.Join('\0', [
            "env", request.Project, request.Profile, request.Directory, .. request.Command,
            "\u0001", .. (request.Keys ?? []).Order(StringComparer.Ordinal),
            "\u0002", .. requestLines ?? [],
            "\u0003", .. (request.Ids ?? []).Select(id => id ?? string.Empty),
            "\u0004", request.Folder ?? string.Empty]);
        var answer = ApprovalAnswer.NoChannel;
        string? refused = null;
        var refusedOutcome = EnvOutcome.Invalid;

        // A run a file the person named shapes is asked every time: its lines are the runner's claim, so an earlier Yes was not about them.
        var own = launch is null && request.Keys is null && request.FileLines is null
            && OwnRun.AppOf(Peer(), request.UnderAgent) is { } app
            && source(admitted) is { } holder
            && folders?.AsksEveryRun() == false
                ? new Projects.RunAllowance(
                    request.Folder ?? request.Directory,
                    (folderFile is null ? Projects.ProjectRecords.Find(holder, request.Project) : folderFile.ProjectIn(holder))?.Id ?? string.Empty,
                    request.Profile,
                    app)
                {
                    StageId = Projects.ProjectRecords.StageId(holder, folderFile?.ProjectIn(holder)?.Name ?? request.Project, request.Profile),
                }
                : null;
        var underYes = false;

        var resolver = new SessionEnvResolver(
            () => ReferenceEquals(Live(), admitted) ? admitted : null,
            source,
            environments.Clock)
        {
            ToPerson = true,
        };

        async ValueTask<bool> Confirm(EnvPreview preview, CancellationToken withdrawn)
        {
            // Checked before anybody is asked, so a person never approves a set its audit line cannot record.
            if (Unrecordable(preview) is { } unrecordable)
            {
                refused = unrecordable;
                return false;
            }

            // Nothing left to ask about: the person typed every value this run gets, for it alone, in the prompt just answered.
            if (preview.Keys.Count == 0 && typedCount > 0)
            {
                return true;
            }

            // The person pressed Run on, or answered the app's card about, exactly these names, items and protection, and nothing else.
            if (launch is not null)
            {
                if (preview.SameAs(launch.Preview))
                {
                    return true;
                }

                (refused, refusedOutcome) = (ChangedSince(launch), EnvOutcome.ChangedWhileAsked);
                return false;
            }

            if (own is not null && folders!.AllowsRun(own))
            {
                underYes = true;
                return true;
            }

            var prompt = EnvReleasePrompt.For(preview, request.Command, request.Directory) with
            {
                FileLines = ShownLines(requestLines ?? [], preview),
                ReleasedFrom = releasingVault?.Name,
                RemembersApp = own?.App,
            };

            answer = await environments.Gate.AskAsync(cooldownKey, prompt, withdrawn).ConfigureAwait(false);

            // A withdrawn question is not a refusal: the resolver tells a lock from a hang-up.
            withdrawn.ThrowIfCancellationRequested();

            if (answer == ApprovalAnswer.AlwaysAllowed && own is not null)
            {
                remember(() => Remember(own));
                answer = ApprovalAnswer.ApprovedOnce;
            }

            return answer.Releases();
        }

        // A project gets its ID the first time something has to name it lastingly, which a Yes does.
        void Remember(Projects.RunAllowance run)
        {
            if ((run.ProjectId.Length == 0 || run.StageId.Length == 0)
                && environments.Save?.Invoke(edited => Projects.ProjectRecords.Ensure(edited, request.Project).Changed) is { Holds: true }
                && source(admitted) is { } open && Projects.ProjectRecords.Find(open, request.Project) is { } record)
            {
                run = run with { ProjectId = record.Id, StageId = Projects.ProjectRecords.StageId(open, record.Name, run.Stage) };
            }

            if (run.ProjectId.Length > 0 && run.StageId.Length > 0)
            {
                folders!.TryAllowRun(run, out _);
            }
        }

        // A runner that sends its keys' IDs has them resolved as its own vault would, ID first within the project.
        async ValueTask<EnvResolved> ResolveWithout(IReadOnlySet<string> typedNames) =>
            folderFile is not null
                ? await resolver.ResolveSealedAsync(folderFile, request.Profile, typedNames, Confirm, cancellationToken).ConfigureAwait(false)
                : References(request) is { } document
                    ? await resolver.ResolveReferencesAsync(document with { Lines = [.. document.Lines.Where(line => !typedNames.Contains(line.Name))] }, Confirm, cancellationToken).ConfigureAwait(false)
                    : await resolver.ResolveAsync(
                        request.Project,
                        request.Profile,
                        request.Keys is { } keys ? [.. keys.Where(key => !typedNames.Contains(key))] : null,
                        Confirm,
                        cancellationToken).ConfigureAwait(false);

        var resolved = await ResolveWithout(new HashSet<string>(StringComparer.Ordinal)).ConfigureAwait(false);

        // A variable on two items with different values is the person's to pick, in keypaste's prompt; the set is then read again.
        if (resolved.LacksOnlyPicks && launch is null && source(admitted) is { } clashing)
        {
            if (await AskClashesAsync(
                resolved.Clashes,
                ValueRequester.Run,
                RequesterIdentity.Current(EnvReleasePrompt.RunnerName),
                string.Empty,
                EnvRequestRules.CommandLine(request.Command),
                $"pick\0{_runRequester}",
                null,
                AuditClient.Of(AuditActor.Terminal, RunnerClient, CoreInfo.Version, null),
                admitted,
                clashing,
                writes: releasingVault is null,
                cancellationToken).ConfigureAwait(false) is { } pickRefused)
            {
                return (pickRefused.Method, Refused(request.Project, request.Profile, EnvOutcome.Declined, pickRefused.Reason), launch);
            }

            resolved = await ResolveWithout(new HashSet<string>(StringComparer.Ordinal)).ConfigureAwait(false);
        }

        // A variable the set names and its stage lacks is asked for in keypaste's prompt where this owner asks for values; a run started
        // in the app is not asked again, and one an owner cannot ask about is told what the stage lacks.
        if (resolved.LacksOnlyMissing && launch is null && _values is not null && source(admitted) is { } holding)
        {
            var asked = await AskMissingAsync(
                resolved.Missing,
                ValueRequester.Run,
                RequesterIdentity.Current(EnvReleasePrompt.RunnerName),
                EnvRequestRules.CommandLine(request.Command),
                request.Directory,
                _runRequester,
                AuditClient.Of(AuditActor.Terminal, RunnerClient, CoreInfo.Version, null),
                admitted,
                holding,
                writes: releasingVault is null,
                cancellationToken).ConfigureAwait(false);

            if (asked.SetRefusal is { } valueRefused)
            {
                return (valueRefused.Method, Refused(request.Project, request.Profile, EnvOutcome.Declined, valueRefused.Reason), launch);
            }

            typed = asked.Typed;
            typedCount = typed.Count;
            resolved = (await ResolveWithout(Names(typed)).ConfigureAwait(false)).Including(typed);
        }

        // What nobody gave a value for is left out, and said, rather than stopping the command.
        if (resolved.StartsWithout() is { Count: > 0 } absent)
        {
            resolved = (await ResolveWithout(Names(typed).Union(absent, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal)).ConfigureAwait(false)).Including(typed).WithLacks(absent);
        }

        var reason = resolved.Outcome switch
        {
            EnvOutcome.Declined => Declined(answer),
            EnvOutcome.ChangedWhileAsked when launch is not null => ChangedSince(launch),
            _ => resolved.Refusal,
        };
        var delivered = refused is not null
            ? Refused(request.Project, request.Profile, refusedOutcome, refused)
            : Deliverable(new EnvReply(resolved, reason));

        // As the run path records them; an approval the runner hung up on before it was used is a cancellation.
        var method = delivered.Set.Outcome switch
        {
            EnvOutcome.Resolved => launch is { Pressed: true } ? AuditMethod.Pressed : underYes ? AuditMethod.OwnRun : AuditMethod.Prompt,
            EnvOutcome.Declined => answer.Releases() ? AuditMethod.Cancelled : answer.ToAuditMethod(),
            _ => MethodOf(delivered.Set.Outcome),
        };

        return (method, delivered, launch);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// The order is the security property. Admitted, then the request's rules, then the exposure and
    /// this computer's rules, a run refused unresolved when run is off for the agent, then resolved under
    /// the admitted lifetime; the person is asked about the names the set holds once what the agent can
    /// see, the name rule, the audit line's room and that no field of the set is Blocked are checked,
    /// every time, whatever the rules allow. The set is read again
    /// after the answer, so an edit saved meanwhile is what leaves. A release whose names are not the
    /// ones the request named, or that one frame cannot carry, is refused before it is recorded.
    /// </para>
    /// <para>
    /// A missing project, a missing profile, an unusable set and one outside the exposure all come back
    /// as <see cref="AuditMethod.OutOfScope"/>, so a run cannot map the vault (THREATS.md T-4); the
    /// reason, which only the audit line keeps, says which. No rule starts a run unasked.
    /// </para>
    /// </remarks>
    public async ValueTask<RunReply> ReleaseRunAsync(RunRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var asked = new RunArguments(
            request.Command,
            request.Directory,
            request.Project,
            request.Project is null ? null : request.Profile,
            request.Keys,
            request.References,
            request.Reason,
            RunRequestRules.DefaultTimeoutSeconds);

        RunReply Answer(RunReply reply) => _recorder.Recorded(
            reply,
            RequestRecords.Run(
                AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel),
                asked,
                request.Program,
                reply.Set.Outcome == EnvOutcome.Resolved ? AuditDecision.Granted : AuditDecision.Denied,
                reply.Method,
                reply.Reason,
                reply.Entries,
                request.Exposure,
                reply.Session,
                VaultNamed(request.Vault),
                reply.Typed) with
            {
                Items = reply.Items,
                Decided = reply.Decided,
            });

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var admitted, out var refusal))
        {
            return Answer(RunRefused(request, refusal.Method == AuditMethod.VaultLocked ? EnvOutcome.Locked : EnvOutcome.NoSession, refusal.Method, refusal.Reason));
        }

        var client = ConnectedClient.Named(request.ClientLabel, request.ClientName);

        RunReply Unanswered(AuditMethod method, string reason) => RunRefused(request, OutcomeOf(method), method, reason);

        // A value typed for this agent's next run is gone once a run is judged with it, so that run is judged once.
        var tookTyped = false;
        var decided = await JudgedAsync(
            new Requester(UnlockWaitKind.Agent, client),
            admitted,
            Unanswered,
            reply => reply.Method == AuditMethod.VaultChanged && !tookTyped,
            () => Decided(
                token => DecideRunAsync(request, asked, connectionId, admitted, () => tookTyped = true, token),
                admitted,
                Unanswered,
                CancellationToken.None,
                cancellationToken),
            cancellationToken).ConfigureAwait(false);

        var delivered = Deliverable(asked, decided with { Session = request.Session });
        var answered = Answer(delivered);

        if (answered.Set.Outcome == EnvOutcome.Resolved)
        {
            Record(admitted, answered.Entries, client, "run");

            _environments?.Narrate?.Invoke($"released {answered.Set.Variables.Count} variable(s) to {client} for `{EnvRequestRules.CommandLine(request.Command)}` once");
        }
        else if (delivered.Set.Outcome == EnvOutcome.Resolved)
        {
            _environments?.Narrate?.Invoke($"refused a run for {client}: {_unrecordedNarration}");
        }

        return answered;
    }

    private async ValueTask<RunReply> DecideRunAsync(
        RunRequest request,
        RunArguments arguments,
        string connectionId,
        SessionLifetime admitted,
        Action tookTyped,
        CancellationToken cancellationToken)
    {
        RunReply Refuse(EnvOutcome outcome, AuditMethod method, string reason, IReadOnlyList<string>? entries = null) =>
            RunRefused(request, outcome, method, reason, entries);

        if (_environments is not { } environments)
        {
            return Refuse(EnvOutcome.NoSession, AuditMethod.NoSession, "the keypaste app with this vault open does not run commands for agents");
        }

        if ((RunRequestRules.Check(arguments) ?? RunRequestRules.CheckProgram(request.Program, request.Command)) is { } problem)
        {
            return Refuse(EnvOutcome.Invalid, AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        if (!EntryExposure.TryCreate(request.Exposure, out var exposure, out var globError))
        {
            return Refuse(EnvOutcome.Invalid, AuditMethod.Failed, $"this bridge's --expose is not usable: {globError}");
        }

        if (!_inner.TryRules(out var rules, out var rulesProblem))
        {
            environments.Narrate?.Invoke($"refused a run: agent rules are not usable: {rulesProblem}");
            return Refuse(EnvOutcome.Unreadable, AuditMethod.Failed, $"agent rules are not usable: {rulesProblem}");
        }

        // Before anything is resolved, so an agent that may not run commands learns nothing of the vault from a run.
        if (!rules.Runs(request.ClientLabel))
        {
            environments.Narrate?.Invoke($"refused a run for {ConnectedClient.Named(request.ClientLabel, request.ClientName)}: run is off for it on this computer");
            return Refuse(EnvOutcome.Unauthorized, AuditMethod.RunOff, "run is off for this agent; a person turns it on in the app's Agents, or with keypaste agents set") with
            {
                Decided = request.ClientLabel is { } label && rules.RunFor(label) is false ? AuditDecider.OfNamedRule($"runs for {label}") : AuditDecider.Default,
            };
        }

        EnvReferenceDocument? document = null;

        if (request.References is { } references)
        {
            List<ReferenceLine> lines = [];

            foreach (var (reference, index) in references.Select((reference, index) => (reference, index)))
            {
                if (reference.Parsed is EntryReference { Entry: var named } && ReservedGroups.IsReserved(named.GroupPath))
                {
                    return Refuse(EnvOutcome.Unauthorized, AuditMethod.OutOfScope, "a reference names a group keypaste keeps for itself");
                }

                lines.Add(new ReferenceLine(reference.Name, reference.Parsed, null, index + 1));
            }

            document = new EnvReferenceDocument(lines, []);
        }

        var answer = ApprovalAnswer.NoChannel;
        IReadOnlyList<string> shown = [];
        IReadOnlyList<string> items = [];
        AuditDecider? decider = null;
        string? refused = null;
        var refusedMethod = AuditMethod.InvalidRequest;

        // A value the person typed with Use once for this agent's request is taken by its first run of that stage, whatever the run's
        // answer, so it goes into one command at most; one the run does not name stays out and is gone.
        var typed = document is null && request.Project is { } typedProject && AgentNames.IsNamed(request.ClientLabel) && _values is { } values
            ? values.TakeOneUse(request.ClientLabel!, typedProject, request.Profile, admitted.Id)
                .Where(value => request.Keys is not { } named || named.Contains(value.Key, StringComparer.Ordinal))
                .ToList()
            : [];
        var typedNames = new HashSet<string>(typed.Select(value => value.Key), StringComparer.Ordinal);
        string? typedLine = null;

        if (typed.Count > 0)
        {
            tookTyped();
        }

        async ValueTask<bool> Confirm(EnvPreview preview, CancellationToken withdrawn)
        {
            var entries = EntriesOf(preview);
            var perKey = entries.Select(entry => EntryName.Shown(entry.Name)).ToList();
            List<string> named = [.. perKey.Distinct(StringComparer.Ordinal)];
            var recordable = AuditedLength(named) <= MaximumAgentRunEntriesBytes;

            // A reply carries only entries its line can hold, so a refusal of a larger set is still recorded.
            shown = recordable ? named : [];
            items = recordable ? [.. preview.Sources.Select(source => source.Item).OfType<string>().Distinct(StringComparer.Ordinal)] : [];

            // What the agent can see first, so a set outside it is refused as out of scope whatever its size (T-4).
            // A File variable is reached as its project's variable is, by its own name.
            if (entries.Any(entry => !EntryExposure.Permits(exposure.Reach(entry.Name, _inner.Tags(entry.Name)), RequestSubject.Parse(entry.Field).Name)))
            {
                (refused, refusedMethod) = ("a variable's item or field is outside what this agent can see through this bridge", AuditMethod.OutOfScope);
                return false;
            }

            if (RunRequestRules.NameProblem([.. preview.Keys, .. typed.Select(value => value.Key).Where(key => !preview.Keys.Contains(key, StringComparer.Ordinal))]) is { } names)
            {
                (refused, refusedMethod) = ($"the set's variables {names}", AuditMethod.InvalidRequest);
                return false;
            }

            if (!recordable)
            {
                (refused, refusedMethod) = ("the run names more items than an agent's run can carry back in one reply", AuditMethod.InvalidRequest);
                return false;
            }

            // Decided for this agent, as its own requests are, so a run is no way around an agent's Block or an item's Always block.
            // A variable whose value is a reference is decided as its source, which the bridge must reach too, and its line names both fields.
            List<(string Field, DecidedRule Decided)> decisions = [];
            List<string?> referred = [];

            foreach (var (name, field) in entries)
            {
                // A File variable is an attachment, which no reference names.
                if (RequestSubject.Parse(field) is { IsAttachment: true } file)
                {
                    referred.Add(null);
                    decisions.Add((field, _inner.Decide(rules, request.ClientLabel, name, file)));
                    continue;
                }

                _inner.Follow(name, field, out var source, out var broken);

                if (broken is not null)
                {
                    (refused, refusedMethod) = ($"{EntryNameSanitizer.Sanitize(field).Text} {broken}", AuditMethod.Unfillable);
                    return false;
                }

                if (source is not null && !EntryExposure.Permits(exposure.Reach(source.Item, _inner.Tags(source.Item)), source.Field))
                {
                    (refused, refusedMethod) = ($"{EntryNameSanitizer.Sanitize(field).Text} is a reference to {source.Shown}, which this agent can't reach through this bridge", AuditMethod.OutOfScope);
                    return false;
                }

                referred.Add(source?.Shown);
                decisions.Add(source is null
                    ? (field, _inner.DecideVariable(rules, request.ClientLabel, name, field))
                    : ($"{field} → {source.Shown}", _inner.Decide(rules, request.ClientLabel, source.Item, source.Field)));
            }

            typedLine = string.Join("; ", decisions.Select(entry => $"{entry.Field} {entry.Decided.Named}").Distinct(StringComparer.Ordinal));

            if (decisions.FirstOrDefault(entry => entry.Decided.Rule == AccessRule.Block) is { Decided.Rule: AccessRule.Block } blocked)
            {
                (refused, refusedMethod) = ($"a variable of the set is blocked: {ApproverHandler.Blocked(blocked.Decided)}", AuditMethod.Blocked);
                decider = AuditDecider.Of(blocked.Decided);
                return false;
            }

            // A run receives a value, a current code or a file served from memory; a type with no release of its own yet never reaches one.
            if (decisions.FirstOrDefault(entry => !FieldRelease.ReachesRun(entry.Decided.Type)) is { Field: { } unreleased } held)
            {
                (refused, refusedMethod) = ($"{unreleased} is a {FieldTypes.Word(held.Decided.Type)}, which a run does not receive yet", AuditMethod.Blocked);
                decider = AuditDecider.Default;
                return false;
            }

            // A denial cools down every run of this connection and each field it asked for, whichever
            // connection asks next and whether a run or a credential request reaches it: another argument,
            // another project from the same agent, or a set sharing one of these fields is not a new question (T-11).
            string[] cooldownKeys =
            [
                "run\0" + connectionId,
                .. entries.Select((entry, i) => _inner.CooldownKey(HeldBy(preview, preview.Keys[i]) ?? entry.Name, RequestSubject.Parse(entry.Field))).Distinct(StringComparer.Ordinal),
            ];

            // Every run is asked, whatever any rule says of its values: a rule approves nothing about what a command does (T-35).
            var prompt = RunPrompt.For(
                request,
                preview.Project,
                preview.Profile,
                [
                    .. preview.Keys.Select((name, i) => new RunPromptVariable(name, perKey[i], entries[i].Field) { Source = referred[i] }),
                    .. typed.Where(value => !preview.Keys.Contains(value.Key, StringComparer.Ordinal)).Select(value => new RunPromptVariable(value.Key, RunPromptVariable.TypedForThisRun, value.Key)),
                ]);

            answer = await environments.Gate.AskAsync(cooldownKeys, prompt, withdrawn, ApprovalGate.Asker(request.ClientLabel, connectionId)).ConfigureAwait(false);

            // A withdrawn question is not a refusal: the resolver tells a lock from a hang-up.
            withdrawn.ThrowIfCancellationRequested();

            return answer.Releases();
        }

        var resolver = new SessionEnvResolver(
            () => ReferenceEquals(Live(), admitted) ? admitted : null,
            environments.VaultFor,
            environments.Clock);

        EnvResolved resolved;

        if (document is not null)
        {
            resolved = await resolver.ResolveReferencesAsync(document, Confirm, cancellationToken).ConfigureAwait(false);
        }
        else if (typed.Count > 0 && request.Keys is { } keys && keys.All(typedNames.Contains))
        {
            // Every name the run asks for was typed for it, so no item is read; the run itself is still asked (T-35).
            var preview = new EnvPreview(request.Project!, []) { Profile = request.Profile, RequiresLiveApproval = EnvProfileNames.IsProtected(request.Profile) };
            resolved = await Confirm(preview, cancellationToken).ConfigureAwait(false)
                ? EnvResolved.Released(request.Project!, [], request.Profile, requiresLiveApproval: preview.RequiresLiveApproval)
                : EnvResolved.Refused(request.Project!, EnvOutcome.Declined, profile: request.Profile);
        }
        else
        {
            var stage = await resolver.ResolveAsync(
                request.Project!,
                request.Profile,
                request.Keys is { } named ? [.. named.Where(key => !typedNames.Contains(key))] : null,
                Confirm,
                cancellationToken).ConfigureAwait(false);

            // A whole stage's run gets a typed value only for a name the stage still lacks; one saved meanwhile is the stage's own.
            resolved = stage;
            typed = [.. typed.Where(value => stage.VariableOf(value.Key) is null)];
        }

        // A variable on two items with different values is the person's to pick, never the agent's; the run waits on it and is read again.
        if (resolved.LacksPicksAlone && environments.VaultFor(admitted) is { } clashing)
        {
            if (await AskClashesAsync(
                resolved.Clashes,
                ValueRequester.Agent,
                RequesterIdentity.Current(ApprovalPrompt.For(request.ClientName, EntryName.Parse("run"), "run", string.Empty, request.ClientLabel).Client),
                request.Reason,
                EnvRequestRules.CommandLine(request.Command),
                "run\0" + connectionId,
                ApprovalGate.Asker(request.ClientLabel, connectionId),
                AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel),
                admitted,
                clashing,
                writes: true,
                cancellationToken).ConfigureAwait(false) is { } pickRefused)
            {
                return Refuse(EnvOutcome.Declined, pickRefused.Method, pickRefused.Reason, shown) with { Items = items };
            }

            resolved = document is not null
                ? await resolver.ResolveReferencesAsync(document, Confirm, cancellationToken).ConfigureAwait(false)
                : await resolver.ResolveAsync(
                    request.Project!,
                    request.Profile,
                    request.Keys is { } again ? [.. again.Where(key => !typedNames.Contains(key))] : null,
                    Confirm,
                    cancellationToken).ConfigureAwait(false);
        }

        resolved = resolved.Including(typed);

        if (resolved.Outcome == EnvOutcome.Resolved)
        {
            return new RunReply(resolved, AuditMethod.Prompt, typed.Count == 0
                ? "a person approved this one run"
                : $"a person approved this one run, with {string.Join(", ", typed.Select(value => value.Key))} typed by the person for it")
            {
                Entries = shown,
                Items = items,
                Typed = typedLine,
            };
        }

        if (refused is not null)
        {
            return Refuse(EnvOutcome.Declined, refusedMethod, refused, shown) with { Items = items, Typed = typedLine, Decided = decider };
        }

        var reason = resolved.Outcome == EnvOutcome.Declined ? Declined(answer) : resolved.Refusal;
        var outcomeMethod = resolved.Outcome == EnvOutcome.Declined ? answer.ToAuditMethod() : MethodOf(resolved.Outcome);

        return new RunReply(resolved, outcomeMethod, reason) { Entries = shown, Items = items, Typed = typedLine };
    }

    /// <summary>A run reply refused before anything was released.</summary>
    private static RunReply RunRefused(RunRequest request, EnvOutcome outcome, AuditMethod method, string reason, IReadOnlyList<string>? entries = null) =>
        new(
            EnvResolved.Refused(
                request.Project ?? EnvReferenceResolution.MixedProject,
                outcome,
                profile: request.Project is null ? EnvReferenceResolution.MixedProfile : request.Profile),
            method,
            reason)
        {
            Entries = entries ?? [],
        };

    /// <summary>
    /// A run's release as it will leave, its session and <c>recorded</c> measured with it: one naming
    /// variables the request did not name, or too large for one frame, is refused, the second naming
    /// the authority it had (T-16).
    /// </summary>
    internal static RunReply Deliverable(RunArguments asked, RunReply reply)
    {
        if (reply.Set.Outcome != EnvOutcome.Resolved)
        {
            return reply;
        }

        var (outcome, method, reason) =
            !RunRequestRules.Answers(asked, reply.Set.Keys)
                ? (EnvOutcome.Unreadable, AuditMethod.Failed, "the resolved variables are not the ones the request named")
                : !ApproverProtocol.Fits(reply with { Recorded = true })
                    ? (EnvOutcome.TooLarge, AuditMethod.Undeliverable, ApproverProtocol.UndeliverableReason(reply.Method))
                    : (EnvOutcome.Resolved, reply.Method, reply.Reason);

        return outcome == EnvOutcome.Resolved
            ? reply
            : new RunReply(EnvResolved.Refused(reply.Set.Project, outcome, profile: reply.Set.Profile), method, reason)
            {
                Entries = reply.Entries,
                Items = reply.Items,
                Session = reply.Session,
            };
    }

    /// <summary>A credential release as it will leave, its session and <c>recorded</c> measured with it; one too large for a frame is refused, naming the authority it had (T-16).</summary>
    private static CredentialReply Deliverable(CredentialReply reply) =>
        reply.Decision == AuditDecision.Granted && !ApproverProtocol.Fits(reply with { Recorded = true })
            ? CredentialRefused(AuditMethod.Undeliverable, ApproverProtocol.UndeliverableReason(reply.Method)) with
            {
                Entry = reply.Entry,
                Session = reply.Session,
            }
            : reply;

    private static CredentialReply CredentialRefused(AuditMethod method, string reason) => new()
    {
        Decision = AuditDecision.Denied,
        Method = method,
        Reason = reason,
    };

    /// <summary>
    /// Decides a request once its line can be written, turning a withdrawal or a failure while deciding
    /// into a refusal that is recorded and answered like any other (law 7).
    /// </summary>
    /// <remarks>
    /// A log that will not open refuses the request at once, so a person is never asked about one this
    /// owner cannot record (T-6). A request withdrawn by the lock that ended its lifetime is refused as
    /// locked, one a reload withdrew from <paramref name="waiting"/> as the vault having changed, and
    /// otherwise as withdrawn.
    /// </remarks>
    private async ValueTask<T> Decided<T>(
        Func<CancellationToken, ValueTask<T>> decide,
        SessionLifetime lifetime,
        Func<AuditMethod, string, T> refused,
        CancellationToken waiting,
        CancellationToken cancellationToken)
    {
        if (!_recorder.Opens)
        {
            return refused(AuditMethod.Failed, RequestRecorder.Unopened);
        }

        try
        {
            return await decide(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!lifetime.IsLive || waiting.IsCancellationRequested)
            {
                var (method, reason) = WithdrawnBy(lifetime, "this was answered");
                return refused(method, reason);
            }

            return refused(AuditMethod.Cancelled, "the request was withdrawn before it was answered");
        }
        catch (Exception ex)
        {
            Unexpected?.Invoke(ex);
            return refused(AuditMethod.Failed, "the request could not be completed");
        }
    }

    /// <summary>What a request the owner withdrew is refused as: the lock that ended its lifetime, or a reload or a merge that kept it.</summary>
    /// <param name="lifetime">The lifetime it was admitted to.</param>
    /// <param name="before">What the withdrawal came before, such as "anybody answered".</param>
    /// <returns>The method and reason its line records.</returns>
    private static (AuditMethod Method, string Reason) WithdrawnBy(SessionLifetime lifetime, string before) =>
        lifetime.IsLive
            ? (AuditMethod.VaultChanged, $"{lifetime.WithdrawnBecause} before {before}")
            : (AuditMethod.VaultLocked, $"the vault was locked before {before}");

    /// <summary>The method a set refused for this outcome is recorded under, when nobody declined it.</summary>
    private static AuditMethod MethodOf(EnvOutcome outcome) => outcome switch
    {
        EnvOutcome.NoProject or EnvOutcome.NoProfile or EnvOutcome.Unusable or EnvOutcome.Unauthorized => AuditMethod.OutOfScope,
        EnvOutcome.Unsaved or EnvOutcome.ChangedOnDisk or EnvOutcome.ChangedWhileAsked => AuditMethod.VaultChanged,
        EnvOutcome.Locked => AuditMethod.VaultLocked,
        EnvOutcome.TooLarge => AuditMethod.Undeliverable,
        EnvOutcome.Invalid => AuditMethod.InvalidRequest,
        _ => AuditMethod.Failed,
    };

    /// <summary>The outcome a set refused under this method carries.</summary>
    private static EnvOutcome OutcomeOf(AuditMethod method) => method switch
    {
        AuditMethod.VaultLocked => EnvOutcome.Locked,
        AuditMethod.Cancelled => EnvOutcome.Declined,
        AuditMethod.VaultChanged => EnvOutcome.ChangedOnDisk,
        _ => EnvOutcome.Unreadable,
    };

    /// <summary>A request's keys as references named by its project and profile, each line under its key's name, or null when it sent no IDs.</summary>
    private static EnvReferenceDocument? References(EnvRequest request) =>
        request is { Keys: { } keys, Ids: { } ids }
            ? new EnvReferenceDocument(
                [.. keys.Zip(ids).Select((pair, index) => new ReferenceLine(pair.First, new EnvReference(request.Project, request.Profile, pair.First, pair.Second), null, index + 1))],
                [])
            : null;

    /// <summary>Whether a request asks for exactly what a Run confirmation named: no other project, environment, directory, command or subset.</summary>
    private static bool Claims(LaunchClaim claim, EnvRequest request) =>
        string.Equals(claim.Project, request.Project, StringComparison.Ordinal)
        && string.Equals(claim.Profile, request.Profile, StringComparison.Ordinal)
        && claim.Command.SequenceEqual(request.Command, StringComparer.Ordinal)
        && request.Keys is null
        && request.FileLines is null
        && PathIdentity.SameFile(claim.Directory, request.Directory);

    private static HashSet<string> Names(IReadOnlyList<EnvVariable> typed) => typed.Select(value => value.Key).ToHashSet(StringComparer.Ordinal);

    private static string ChangedSince(LaunchClaim claim) =>
        $"{claim.Project}'s variables changed after you started the run in the app";

    /// <summary>Each source entry of a released set, once, as every prompt and audit line writes it.</summary>
    private static List<string> EntriesOf(EnvResolved set) =>
        [.. set.Entries.Select(EntryName.Shown)];

    /// <summary>The most bytes a <c>keypaste run --session</c> line's <c>entries</c> may take: the record cap less the 2 KiB the rest of the line keeps, so the line fits after the person has answered.</summary>
    public const int MaximumAuditedEntriesBytes = AuditLog.MaximumRecordBytes - 2048;

    /// <summary>The most bytes an agent's run line's <c>entries</c> may take, because its reply carries them back to the bridge in one ordinary frame.</summary>
    public const int MaximumAgentRunEntriesBytes = 2048;

    /// <summary>Why a run of this set is refused before anyone is asked, because one audit line could not name its entries; null when it could.</summary>
    /// <param name="preview">The set's names and the entries they come from, as a confirmation shows them.</param>
    /// <returns>The refusal, or null.</returns>
    public static string? Unrecordable(EnvPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);

        return AuditedLength([.. EntriesOf(preview).Select(entry => EntryName.Shown(entry.Name)).Distinct(StringComparer.Ordinal)]) > MaximumAuditedEntriesBytes
            ? "the run names more items than one audit line can record"
            : null;
    }

    /// <summary>Whether a released set fits the one reply that carries it to a run; a set that does not is refused whole.</summary>
    /// <param name="set">The set, as this owner would release it.</param>
    /// <returns><see langword="true"/> when it fits.</returns>
    public static bool Sendable(EnvResolved set)
    {
        ArgumentNullException.ThrowIfNull(set);

        return ApproverProtocol.Fits(new EnvReply(set, set.Refusal));
    }

    /// <summary>The entry and field behind each name a run would inject, in the preview's order.</summary>
    private static List<(EntryName Name, string Field)> EntriesOf(EnvPreview preview) =>
    [
        .. preview.Keys.Select(key => preview.Sources.FirstOrDefault(source => string.Equals(source.Key, key, StringComparison.Ordinal)) is { } source
            ? (source.Entry, source.Field)
            : (new EntryName(string.Empty, key), key)),
    ];

    /// <summary>The item a variable comes from, by its UUID, or null when the preview names none.</summary>
    private static EntryName? HeldBy(EnvPreview preview, string key) =>
        preview.Sources.FirstOrDefault(source => string.Equals(source.Key, key, StringComparison.Ordinal))?.HeldBy;

    private static int AuditedLength(IReadOnlyList<string> entries)
    {
        using var buffer = new MemoryStream();

        using (var writer = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            foreach (var entry in entries)
            {
                writer.WriteStringValue(entry);
            }

            writer.WriteEndArray();
        }

        return (int)buffer.Length;
    }


    private void Record(SessionLifetime lifetime, IEnumerable<string> entries, string client, string how, string? item = null)
    {
        lock (_ledgerGate)
        {
            if (_ledger is not { } ledger || !ReferenceEquals(ledger.Lifetime, lifetime))
            {
                ledger = (lifetime, new ReleaseLedger());
                _ledger = ledger;
            }

            ledger.Ledger.Record(entries, client, how, _clock.GetUtcNow(), item);
        }
    }

    /// <inheritdoc/>
    public async ValueTask<LockReply> LockAsync(LockRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return new LockReply(false, refusal.Reason);
        }

        var (locked, reason) = await LockNowAsync(lifetime, cancellationToken).ConfigureAwait(false);

        return new LockReply(locked, reason);
    }

    /// <inheritdoc/>
    /// <remarks>Answered as <c>keypaste lock</c> is, asking nobody, since it only takes access away, and recorded nowhere.</remarks>
    public async ValueTask<BrowserReply> LockBrowserAsync(BrowserLockRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal, browser: true))
        {
            return new BrowserReply(BrowserRefusal(refusal.Method), refusal.Reason);
        }

        var (locked, reason) = await LockNowAsync(lifetime, cancellationToken).ConfigureAwait(false);

        return new BrowserReply(locked ? BrowserOutcome.Done : BrowserOutcome.Refused, reason);
    }

    /// <inheritdoc/>
    /// <remarks>A pairing granted binds this connection to it, as a check that proves it does.</remarks>
    public async ValueTask<BrowserReply> PairBrowserAsync(BrowserPairRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var reply = await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.PairAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserReply(outcome, reason),
            admitted: null,
            cancellationToken,
            new BrowserWait(BrowserAct.Pair, null, null)).ConfigureAwait(false);

        Bind(connectionId, request.Session, reply);
        return reply;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Whatever the check finds, the connection is bound to no pairing but the one it proves, so a fill names only a pairing
    /// this connection proved in this unlock.
    /// </remarks>
    public async ValueTask<BrowserReply> CheckBrowserAsync(BrowserCheckRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (_attached.TryGetValue(connectionId, out var attachment))
        {
            attachment.Pairing = null;
        }

        var reply = await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.CheckAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserReply(outcome, reason),
            admitted: null,
            cancellationToken).ConfigureAwait(false);

        Bind(connectionId, request.Session, reply);
        return reply;
    }

    /// <summary>Ends every connection's binding to a pairing the person removed, so none of them fills under it again.</summary>
    /// <param name="pairing">The pairing's name.</param>
    public void Unbind(string pairing)
    {
        ArgumentNullException.ThrowIfNull(pairing);

        foreach (var attachment in _attached.Values)
        {
            if (string.Equals(attachment.Pairing, pairing, StringComparison.Ordinal))
            {
                attachment.Pairing = null;
            }
        }
    }

    /// <summary>Binds a browser's connection to the pairing a reply proved, while it is still attached to the session it asked under.</summary>
    private void Bind(string connectionId, string session, BrowserReply reply)
    {
        if (reply is { Outcome: BrowserOutcome.Done, Pairing: { } pairing }
            && _attached.TryGetValue(connectionId, out var attachment)
            && attachment.Browser is not null
            && string.Equals(attachment.Session, session, StringComparison.Ordinal))
        {
            attachment.Pairing = pairing;
        }
    }

    /// <inheritdoc/>
    public async ValueTask<BrowserListReply> ListBrowserAsync(BrowserListRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!IsBoundTo(connectionId, request.Pairing))
        {
            return new BrowserListReply(BrowserOutcome.NotPaired, _unbound);
        }

        var reply = await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.ListAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserListReply(outcome, reason),
            admitted: null,
            cancellationToken,
            new BrowserWait(BrowserAct.List, request.Pairing, request.Url)).ConfigureAwait(false);

        return reply.Outcome == BrowserOutcome.Done ? reply : reply with { Names = [] };
    }

    /// <inheritdoc/>
    /// <remarks>The login leaves only while the lifetime the request was admitted to is live and nothing withdrew it.</remarks>
    public async ValueTask<BrowserFillReply> ReleaseBrowserAsync(BrowserReleaseRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        SessionLifetime? admitted = null;
        var waiting = CancellationToken.None;

        if (!IsBoundTo(connectionId, request.Pairing))
        {
            return new BrowserFillReply(BrowserOutcome.NotPaired, _unbound);
        }

        var reply = await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.ReleaseAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserFillReply(outcome, reason),
            (lifetime, wait) => (admitted, waiting) = (lifetime, wait),
            cancellationToken,
            new BrowserWait(BrowserAct.Fill, request.Pairing, request.Url, request.Uuid)).ConfigureAwait(false);

        if (reply.Outcome != BrowserOutcome.Done)
        {
            return reply with { Logins = [] };
        }

        if (admitted is null || !admitted.TryCommitAfter(waiting))
        {
            var (method, reason) = admitted is null ? (AuditMethod.VaultLocked, _lockedReason) : WithdrawnBy(admitted, "the login was sent");
            return new BrowserFillReply(BrowserRefusal(method), reason);
        }

        return ApproverProtocol.Fits(reply) ? reply : new BrowserFillReply(BrowserOutcome.Refused, "the login would not fit one reply");
    }

    /// <inheritdoc/>
    public async ValueTask<BrowserReply> ShowBrowserAsync(BrowserShowRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!_attached.TryGetValue(connectionId, out var attachment) || attachment.Pairing is null)
        {
            return new BrowserReply(BrowserOutcome.NotPaired, _unbound);
        }

        return await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.ShowAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserReply(outcome, reason),
            admitted: null,
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask<BrowserGenerateReply> GenerateBrowserAsync(BrowserGenerateRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!IsBoundTo(connectionId, request.Pairing))
        {
            return new BrowserGenerateReply(BrowserOutcome.NotPaired, _unbound);
        }

        var reply = await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.GenerateAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserGenerateReply(outcome, reason),
            admitted: null,
            cancellationToken,
            new BrowserWait(BrowserAct.Generate, request.Pairing, request.Url)).ConfigureAwait(false);

        return reply.Outcome == BrowserOutcome.Done ? reply : reply with { Password = string.Empty, Generated = string.Empty };
    }

    /// <inheritdoc/>
    public async ValueTask<BrowserSaveReply> SaveBrowserAsync(BrowserSaveRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!IsBoundTo(connectionId, request.Pairing))
        {
            return new BrowserSaveReply(BrowserOutcome.NotPaired, _unbound);
        }

        return await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.SaveAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserSaveReply(outcome, reason),
            admitted: null,
            cancellationToken,
            new BrowserWait(ActOf(request.Write), request.Pairing, request.Url, request.Uuid)).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>The code leaves only while the lifetime the request was admitted to is live and nothing withdrew it.</remarks>
    public async ValueTask<BrowserCodeReply> CodeBrowserAsync(BrowserCodeRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        SessionLifetime? admitted = null;
        var waiting = CancellationToken.None;

        if (!IsBoundTo(connectionId, request.Pairing))
        {
            return new BrowserCodeReply(BrowserOutcome.NotPaired, _unbound);
        }

        var reply = await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.CodeAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserCodeReply(outcome, reason),
            (lifetime, wait) => (admitted, waiting) = (lifetime, wait),
            cancellationToken,
            new BrowserWait(BrowserAct.Code, request.Pairing, request.Url, request.Uuid)).ConfigureAwait(false);

        if (reply.Outcome != BrowserOutcome.Done)
        {
            return reply with { Code = string.Empty };
        }

        if (admitted is null || !admitted.TryCommitAfter(waiting))
        {
            var (method, reason) = admitted is null ? (AuditMethod.VaultLocked, _lockedReason) : WithdrawnBy(admitted, "the code was sent");
            return new BrowserCodeReply(BrowserRefusal(method), reason);
        }

        return reply;
    }

    private const string _unbound = "this connection has proved no pairing of that name; check it first";

    /// <summary>Whether a browser's connection is bound to the pairing a list or release names, as only a check or a pairing on it binds one.</summary>
    private bool IsBoundTo(string connectionId, string pairing) =>
        !_attached.TryGetValue(connectionId, out var attachment)
        || attachment.Browser is null
        || string.Equals(attachment.Pairing, pairing, StringComparison.Ordinal);

    /// <summary>
    /// Admits a browser's pairing, pairing check, list, release or show on a browser's attachment to the live session and has
    /// <see cref="_browsers"/> decide it, withdrawn by a lock or a reload as a person's question is; <paramref name="admitted"/>
    /// is told the lifetime it was admitted to and the wait a release must commit after. One that reads or writes the vault carries
    /// <paramref name="waits"/> and waits for a reload first; a check, a show and a lock read no item and are answered at once.
    /// One a reload overtakes after that wait is refused, not judged again as <see cref="JudgedAsync"/> does, since its decision is
    /// recorded as it is made and a one-time code or a continued fill is spent by it.
    /// </summary>
    private async ValueTask<T> DecideBrowserAsync<T>(
        string vault,
        string session,
        string connectionId,
        Func<IBrowserRequests, BrowserIdentity, CancellationToken, ValueTask<T>> decide,
        Func<BrowserOutcome, string, T> refused,
        Action<SessionLifetime, CancellationToken>? admitted,
        CancellationToken cancellationToken,
        BrowserWait? waits = null)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!TryAdmit(vault, session, connectionId, out var lifetime, out var refusal, browser: true))
        {
            return refused(BrowserRefusal(refusal.Method), refusal.Reason);
        }

        if (_browsers is not { } browsers || !_attached.TryGetValue(connectionId, out var attachment) || attachment.Browser is not { } browser)
        {
            return refused(BrowserOutcome.Refused, "this keypaste process does not pair browsers or fill logins in them");
        }

        if (waits is { } wait)
        {
            // A browser no pairing names waits as an agent does.
            var requester = wait.Pairing is { } named ? new Requester(UnlockWaitKind.Browser, named) : new Requester(UnlockWaitKind.Agent, "browser");
            var until = _clock.GetUtcNow() + WaitingToUnlock.Expiry;

            if (await HoldAsync(requester, lifetime, () => browsers.Awaited(wait.Act, wait.Uuid) ?? _environments?.VaultFor(lifetime), until, cancellationToken).ConfigureAwait(false) is { } ended)
            {
                RecordUnreloaded(browser, wait, ended.Method, ended.Reason, lifetime);
                return refused(BrowserRefusal(ended.Method), ended.Reason);
            }
        }

        var waiting = lifetime.Waiting;
        admitted?.Invoke(lifetime, waiting);
        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
        Withdrawals.AddOwner(waiting);

        return await Decided(
            token => decide(browsers, browser, token),
            lifetime,
            (method, reason) => refused(BrowserRefusal(method), reason),
            waiting,
            withdrawn.Token).ConfigureAwait(false);
    }

    /// <summary>What a browser is told for a request refused under this method: locked when no unlock answers it, otherwise refused.</summary>
    private static BrowserOutcome BrowserRefusal(AuditMethod method) =>
        method is AuditMethod.VaultLocked or AuditMethod.NoSession ? BrowserOutcome.Locked : BrowserOutcome.Refused;

    /// <summary>Has the owner lock, and waits for the lock to end <paramref name="lifetime"/>.</summary>
    /// <remarks>
    /// The lock runs on its own, since an owner's lock waits for its connections to end, and the reply waits for it to
    /// end the session it was asked under. The reply is then the confirmation, and nothing more is asked on a connection the
    /// lock is closing.
    /// </remarks>
    private async ValueTask<(bool Locked, string Reason)> LockNowAsync(SessionLifetime lifetime, CancellationToken cancellationToken)
    {
        if (_lockNow is not { } lockNow)
        {
            return (false, "the keypaste app with this vault open cannot be locked from outside");
        }

        _ = Task.Run(lockNow, CancellationToken.None);
        await EndedAsync(lifetime, cancellationToken).ConfigureAwait(false);

        return lifetime.IsLive ? (false, "the request ended before the vault was locked") : (true, string.Empty);
    }

    /// <inheritdoc/>
    public void Disconnected(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        _attached.TryRemove(connectionId, out _);
        DiscardStaged(connectionId);

        // A terminal that went before its receipt never had the link, as far as anyone can tell, so the link is ended now.
        if (_receipts.TryGetValue(connectionId, out var pending))
        {
            Unreceived(connectionId, pending.Id);
        }
    }

    private SessionLifetime? Live() => _lifetime() is { IsLive: true } lifetime ? lifetime : null;

    /// <summary>Completes once the lifetime has ended, or once nobody is waiting for the answer.</summary>
    private static async Task EndedAsync(SessionLifetime lifetime, CancellationToken cancellationToken)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = lifetime.Ended.Register(() => ended.TrySetResult());

        try
        {
            await ended.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The peer has gone or the listener is stopping; the caller reads the lifetime either way.
        }
    }

    /// <summary>
    /// A runner's file lines as a prompt shows them, each as <see cref="ShownLine"/> writes it, and each <c>NAME ← KEY</c> naming
    /// the variable the vault released for its key, as <see cref="EnvReleasePrompt.Moved"/> writes it.
    /// </summary>
    private static List<string> ShownLines(IReadOnlyList<string> lines, EnvPreview preview)
    {
        var released = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var source in preview.Sources)
        {
            released.TryAdd(source.Key, source.Field);
        }

        return [.. lines.Select(line =>
        {
            var arrow = line.IndexOf(_fileLineArrow, StringComparison.Ordinal);

            // A literal is NAME=value, and a name holds no '=', so only a reference line has the arrow before any '='.
            if (arrow > 0 && !line.AsSpan(0, arrow).Contains('=')
                && line[(arrow + _fileLineArrow.Length)..] is var key && released.TryGetValue(key, out var variable))
            {
                line = $"{line[..arrow]}{_fileLineArrow}{EnvReleasePrompt.Moved(key, variable)}";
            }

            return ShownLine(line);
        })];
    }

    /// <summary>A runner's file line as a prompt shows it: one line, nothing that draws anything else.</summary>
    private static string ShownLine(string line) =>
        DisplayTextSanitizer.Sanitize(line.Replace('\n', '\0').Replace('\r', '\0').Replace('\t', '\0')).Text;

    /// <summary>What separates a runner's file line's name from the key it reads, as <c>keypaste run</c> writes it.</summary>
    private const string _fileLineArrow = " ← ";

    /// <summary>The reply as it will leave: a set too large for one frame is refused whole before anything records it as released.</summary>
    private static EnvReply Deliverable(EnvReply reply) =>
        reply.Set.Outcome == EnvOutcome.Resolved && !ApproverProtocol.Fits(reply)
            ? Refused(reply.Set.Project, reply.Set.Profile, EnvOutcome.TooLarge)
            : reply;

    private static EnvReply Refused(string project, string profile, EnvOutcome outcome, string reason) =>
        new(EnvResolved.Refused(project, outcome, profile: profile), reason);

    /// <summary>A run refused at admission, saying whether the vault is locked or the request belongs to no session.</summary>
    private static EnvReply Refused(string project, string profile, (AuditMethod Method, string Reason) refusal) =>
        Refused(project, profile, refusal.Method == AuditMethod.VaultLocked ? EnvOutcome.Locked : EnvOutcome.NoSession, refusal.Reason);

    /// <summary>The vault a request refused at admission is recorded against: this one, only when the request named it.</summary>
    private string? VaultNamed(string vault) => _vault.Names(vault) ? _vault.Key : null;

    private static EnvReply Refused(string project, string profile, EnvOutcome outcome)
    {
        var refused = EnvResolved.Refused(project, outcome, profile: profile);
        return new(refused, refused.Refusal);
    }

    private static string Declined(ApprovalAnswer answer) => answer switch
    {
        ApprovalAnswer.Denied => "the person asked said no",
        ApprovalAnswer.TimedOut => "nobody answered the prompt in time",
        ApprovalAnswer.Busy => "another request is waiting for an answer; ask again once it has one",
        ApprovalAnswer.Cooldown => "the same request was refused a moment ago; wait a minute before asking again",
        ApprovalAnswer.Cancelled => "the request was withdrawn before anybody answered",
        _ => "the prompt could not be shown, so nobody was asked",
    };

    /// <summary>
    /// Admits a request to the live session from the kind of attachment that may make it: a browser's makes only the requests
    /// <paramref name="browser"/> marks, and no other attachment makes those.
    /// </summary>
    private bool TryAdmit(
        string vault,
        string session,
        string connectionId,
        [NotNullWhen(true)] out SessionLifetime? lifetime,
        out (AuditMethod Method, string Reason) refusal,
        bool browser = false)
    {
        ArgumentNullException.ThrowIfNull(connectionId);

        lifetime = Live();
        refusal = default;

        if (lifetime is null)
        {
            refusal = (AuditMethod.VaultLocked, _lockedReason);
        }
        else if (!_attached.TryGetValue(connectionId, out var attachment))
        {
            refusal = (AuditMethod.NoSession, "the request came from a connection attached to no unlock of the vault");
        }
        else if ((attachment.Browser is not null) != browser)
        {
            refusal = (AuditMethod.InvalidRequest, browser
                ? "only a browser's connection pairs, checks a pairing, fills, generates, saves or locks for a browser"
                : "a browser's connection only pairs, checks a pairing, fills, generates a password, saves a login and locks");
        }
        else if (!_vault.Names(vault))
        {
            refusal = (AuditMethod.NoSession, "the request named a different vault from its attachment");
        }
        else if (!string.Equals(attachment.Session, session, StringComparison.Ordinal)
            || !string.Equals(session, lifetime.Id, StringComparison.Ordinal))
        {
            refusal = (AuditMethod.NoSession, "the request belongs to an unlock of the vault that has ended");
        }
        else
        {
            attachment.LastRequestAt = _clock.GetUtcNow();
            return true;
        }

        lifetime = null;
        return false;
    }

    /// <summary>One attached connection: what it named, when it attached, who it says it serves and when it last asked.</summary>
    private sealed class Attachment(string vault, string session, AttachClient? client, DateTimeOffset attachedAt)
    {
        private long _lastRequestTicks;
        private string? _pairing;

        internal string Vault { get; } = vault;

        internal string Session { get; } = session;

        internal AttachClient? Client { get; } = client;

        internal DateTimeOffset AttachedAt { get; } = attachedAt;

        internal IReadOnlyList<string> Exposure { get; init; } = [];

        /// <summary>The KeePassXC-Browser build a browser's attachment named, or null for any other attachment.</summary>
        internal BrowserIdentity? Browser { get; init; }

        /// <summary>The pairing the last check or pairing on a browser's connection proved, or null.</summary>
        internal string? Pairing
        {
            get => Volatile.Read(ref _pairing);
            set => Volatile.Write(ref _pairing, value);
        }

        internal DateTimeOffset LastRequestAt
        {
            get => new(Interlocked.Read(ref _lastRequestTicks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _lastRequestTicks, value.UtcTicks);
        }
    }
}
