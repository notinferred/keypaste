using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Launch;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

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
/// The owner checks the attached session, visibility and permissions for the run. The bridge starts the command only after the owner allows it.
/// </para>
/// <para>
/// A browser's attachment, which names the KeePassXC-Browser build its relay was started for, makes only a pairing, a pairing
/// check, a list, a release, a show, a lock, a generated password, a login's save or update and a one-time code, and no other
/// attachment makes those. Its lock is answered as
/// <c>keypaste lock</c>'s; the others are decided by the <see cref="IBrowserRequests"/> this owner was given, and refused without one.
/// </para>
/// <para>
/// The owner uses its own log so a caller cannot redirect agent records. It refuses any release it cannot record.
/// Attaching and locking release nothing and are not recorded.
/// </para>
/// <para>
/// Reaching the endpoint at all is what the operating system authenticates (THREATS.md T-10). The
/// session identifier is not a secret; it says which unlocked lifetime a request belongs to. What an
/// attaching bridge says about its client is display only (T-3), but for the name its settings are kept under: every request on the
/// connection is decided as the <see cref="AskingAgent"/> read when it attached, and one that gives another name is refused.
/// </para>
/// </remarks>
public sealed partial class SessionAuthority : IApproverHandler
{
    private const string _lockedReason = "the vault is locked";
    private const string _unrecordedNarration = "the audit log could not be written, so nothing was sent";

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
        _inner.Connected = RunsOf;
        _inner.ToolAnswered += OnToolAnswered;
        _inner.SwitchesKeptOff += OnSwitchesKeptOff;
    }

    /// <summary>What made the programs that asked in this process, and the runs agents are allowed things in.</summary>
    internal AgentRuns Runs { get; init; } = AgentRuns.OfThisProcess;

    /// <summary>Raised, on the thread that changed them, after the rules changed.</summary>
    public event EventHandler? RulesChanged
    {
        add => _inner.RulesChanged += value;
        remove => _inner.RulesChanged -= value;
    }

    /// <summary>Raised, on the thread that made it, when a change to the rules holds and its line could not be written.</summary>
    public event EventHandler? RulesChangeUnrecorded;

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
                        pair.Value.LastRequestAt) { Exposure = pair.Value.Exposure, Folder = pair.Value.Client.Folder, HasAsked = pair.Value.HasAsked, Maker = pair.Value.Asking.Maker, Run = pair.Value.Asking.Run })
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

    /// <inheritdoc/>
    public string NameOf(AttachClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        return client.Label is { } label && McpClientCatalog.Find(label) is { } known ? known.DisplayName : AskWords.AgentName(client.Label ?? client.Name ?? string.Empty);
    }

    /// <inheritdoc/>
    public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        _attached.TryRemove(connectionId, out var earlier);
        _handingOver.TryRemove(connectionId, out _);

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

        // A bridge attaches again before each request and to say it is still there, neither of which is a request.
        var before = browser is null && earlier is { Browser: null } && earlier.Session == lifetime.Id ? earlier : null;
        var attachment = new Attachment(request.Vault, lifetime.Id, request.Client, before?.AttachedAt ?? now)
        {
            LastRequestAt = before?.LastRequestAt ?? now,
            HasAsked = before?.HasAsked ?? false,
            Exposure = request.Exposure ?? [],
            Bridge = request.Bridge,
            Asking = AskingOn(request, connectionId),
            Waited = request.Waited,
            Browser = browser,
            HandsOver = request.HandsOver,
            HandsOverAll = request.HandsOverAll,
            HidesNames = request.HidesNames,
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
            HandsOver = browser is null,
            HandsOverAll = browser is null,
        });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Use the attached client for attribution because the listing carries no identity. Record the count and IDs of the items sent.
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

        if (!TryAdmitAgent(request.Vault, request.Session, connectionId, request.ClientLabel, out var lifetime, out var asker, out var refusal))
        {
            return Answer(new NamesReply(false, [], refusal.Reason, true) { Refusal = refusal.Method });
        }

        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Ended);
        static NamesReply Refused(AuditMethod method, string reason) => new(false, [], reason, true) { Refusal = method };

        ValueTask<NamesReply> Judge() => Decided(token => _inner.ListAsync(request, asker, token), lifetime, Refused, lifetime.Ended, withdrawn.Token);

        var reply = request.Waits
            ? await JudgedAsync(
                AgentOn(asker, attachment?.Client?.Name),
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

        if (!TryAdmitAgent(request.Vault, request.Session, connectionId, request.ClientLabel, out var lifetime, out var asker, out var refusal))
        {
            return Answer(new FindReply(false, [], refusal.Reason, true) { Refusal = refusal.Method });
        }

        using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Ended);

        // What a search raises ends with the connection it came on.
        LateAsk.Current = Late(connectionId, finishes: false, string.Empty, string.Empty, waits: false);
        static FindReply Refused(AuditMethod method, string reason) => new(false, [], reason, true) { Refusal = method };

        ValueTask<FindReply> Judge() => Decided(token => _inner.FindAsync(request, asker, token), lifetime, Refused, lifetime.Ended, withdrawn.Token);

        var reply = request.Waits
            ? await JudgedAsync(
                AgentOn(asker, attachment?.Client?.Name),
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

        return await RequestThroughAsync(request, connectionId, (asker, token) => ReadAsync(request, asker, token), waits: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Admits, decides, commits and records a request for one field as <see cref="RequestAsync"/> does, with <paramref name="decide"/>
    /// deciding it: the owner's handler asking under the rules, or releasing a field the person already chose in a value prompt.
    /// <paramref name="waits"/> is false for a field found while deciding another request, which is judged again whole or not at all.
    /// </summary>
    private async ValueTask<CredentialReply> RequestThroughAsync(
        CredentialRequest request,
        string connectionId,
        Func<AskingAgent, CancellationToken, ValueTask<CredentialReply>> decide,
        bool waits,
        CancellationToken cancellationToken)
    {
        var seen = request.Reason;

        AuditRecord LineOf(CredentialReply told)
        {
            var reply = Unfound.AsLogged(told);
            return RequestRecords.Credential(
                AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel),
                request.Entry,
                request.Field,
                seen,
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
            };
        }

        CredentialReply Answer(CredentialReply reply) => _recorder.Recorded(reply, LineOf(reply));

        if (!TryAdmitAgent(request.Vault, request.Session, connectionId, request.ClientLabel, out var lifetime, out var asker, out var refusal))
        {
            return Answer(CredentialRefused(refusal.Method, refusal.Reason));
        }

        // Before anybody is asked: its bridge would give the agent the value without asking again. Every bridge shows this method's reason.
        if (!AsksAgain(connectionId, alone: true))
        {
            return Answer(CredentialRefused(AuditMethod.InvalidRequest, OlderSides.BridgeToRestart));
        }

        var client = ConnectedClient.Named(request.ClientLabel, request.ClientName);

        async ValueTask<CredentialReply> Judge()
        {
            var waiting = lifetime.Waiting;
            using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
            Withdrawals.AddOwner(waiting);
            var release = new Release(lifetime, waiting);

            var reply = await Decided(
                token => decide(asker, token),
                lifetime,
                CredentialRefused,
                waiting,
                withdrawn.Token).ConfigureAwait(false);

            if (!release.Stands && (reply.Decision == AuditDecision.Granted || reply.Method == AuditMethod.Cancelled))
            {
                // The released string is dropped here, never sent: the lock or the reload came before the release.
                var (method, reason) = release.StoppedBefore(reply.Decision == AuditDecision.Granted ? "this was released" : "anybody answered");
                reply = CredentialRefused(method, reason) with { Entry = reply.Entry, Item = reply.Item };
            }

            release.Stops = reply.Stops;
            return reply.Decision == AuditDecision.Granted ? reply with { Release = release, HandOver = release.Id } : reply;
        }

        CredentialReply judged;

        if (waits)
        {
            (judged, seen) = await AnsweredLaterAsync(
                connectionId,
                ApproverProtocol.Encode(request with { Session = string.Empty, Reason = string.Empty, ClientName = null, ClientVersion = null, Waits = true }),
                request.Reason,
                request.Waits,
                () => JudgedAsync(AgentOn(asker, request.ClientName), lifetime, CredentialRefused, reply => reply.Method == AuditMethod.VaultChanged, Judge, cancellationToken),
                CredentialRefused).ConfigureAwait(false);
        }
        else
        {
            var late = LateAsk.Current;
            judged = late is { Finishes: false } && IsAskedInAnotherCall(late) ? CredentialRefused(AuditMethod.TimedOut, NotAnsweredYet) : await Judge().ConfigureAwait(false);
            seen = late?.Reason ?? seen;
        }

        var delivered = Deliverable(judged with { Session = request.Session });
        var answered = Answer(delivered);

        if (answered is { Decision: AuditDecision.Granted, Release: Release granted })
        {
            // Copied out of the reply, so the value isn't kept for as long as its bridge may ask.
            var (entry, item, session, typed, how) = (answered.Entry, answered.Item, answered.Session, answered.Typed, AuditLog.Wire(answered.Method));

            Leaves(
                granted,
                connectionId,
                given: () =>
                {
                    if (entry is not null)
                    {
                        Record(lifetime, [entry], client, how, item);
                    }
                },
                unsent: (method, reason) => LineOf(CredentialRefused(method, reason) with { Entry = entry, Item = item, Session = session, Typed = typed }));
        }
        else if (delivered.Decision == AuditDecision.Granted)
        {
            _environments?.Narrate?.Invoke($"refused {delivered.Entry} for {client}: {_unrecordedNarration}");
        }

        return answered.Decision == AuditDecision.Denied && ToldInstead(asker, request.Exposure, answered.Method) is { } told
            ? CredentialRefused(NothingGiven.Method, told) with { Session = answered.Session, Recorded = answered.Recorded }
            : answered;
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

        var seen = request.Reason;

        AuditRecord RefusalOf(SetReply told)
        {
            var reply = Unfound.AsLogged(told);
            return RequestRecords.SetRefused(auditClient, set, request.Items, seen, reply.Method, reply.Reason, reply.Entries, request.Exposure, reply.Session, VaultNamed(request.Vault)) with { Items = reply.Items, Decided = reply.Decided };
        }

        SetReply Answer(SetReply reply) => _recorder.Recorded(
            reply,
            reply.Decision == AuditDecision.Granted
                ? RequestRecords.SetReleased(auditClient, set, request.Items, seen, reply.Fields, reply.Reason, request.Exposure, reply.Session, VaultNamed(request.Vault))
                : [RefusalOf(reply)]);

        if (!TryAdmitAgent(request.Vault, request.Session, connectionId, request.ClientLabel, out var lifetime, out var asker, out var refusal))
        {
            return Answer(SetRefused(refusal.Method, refusal.Reason, []));
        }

        // Before anybody is asked, as for one value.
        if (!AsksAgain(connectionId, alone: false))
        {
            return Answer(SetRefused(AuditMethod.InvalidRequest, OlderSides.BridgeToRestart, []));
        }

        async ValueTask<SetReply> Judge()
        {
            var waiting = lifetime.Waiting;
            using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
            Withdrawals.AddOwner(waiting);
            var release = new Release(lifetime, waiting);

            var judged = await Decided(
                token => PastSwitchesAsync(
                    new SwitchesNeeded(asker, request.Exposure, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason)) { ReadsValues = SetRequest.Check(request.Items, request.Reason) is null },
                    () => _inner.RequestSetAsync(request, asker, token),
                    reply => Lacked(request.Items.Any(item => IsOutsideProjects(item.Entry)), reply.Method, reply.Logged),
                    (method, reason) => SetRefused(method, reason, []),
                    token),
                lifetime,
                (method, reason) => SetRefused(method, reason, []),
                waiting,
                withdrawn.Token).ConfigureAwait(false);

            if (!release.Stands && (judged.Decision == AuditDecision.Granted || judged.Method == AuditMethod.Cancelled))
            {
                // The released strings are dropped here, never sent: the lock or the reload came before the release.
                var (method, reason) = release.StoppedBefore(judged.Decision == AuditDecision.Granted ? "this was released" : "anybody answered");
                judged = SetRefused(method, reason, judged.Entries) with { Items = judged.Items };
            }

            release.Stops = judged.Stops;
            return judged.Decision == AuditDecision.Granted ? judged with { Release = release, HandOver = release.Id } : judged;
        }

        (var reply, seen) = await AnsweredLaterAsync(
            connectionId,
            ApproverProtocol.Encode(request with { Session = string.Empty, Reason = string.Empty, ClientName = null, ClientVersion = null, Waits = true }),
            request.Reason,
            request.Waits,
            () => JudgedAsync(
                AgentOn(asker, request.ClientName),
                lifetime,
                (method, reason) => SetRefused(method, reason, []),
                judged => judged.Method == AuditMethod.VaultChanged,
                Judge,
                cancellationToken),
            (method, reason) => SetRefused(method, reason, [])).ConfigureAwait(false);

        reply = reply with { Session = request.Session };

        if (reply.Decision == AuditDecision.Granted && !ApproverProtocol.Fits(reply with { Recorded = true }))
        {
            reply = SetRefused(AuditMethod.Undeliverable, ApproverProtocol.UndeliverableReason(reply.Method), reply.Entries) with { Items = reply.Items, Session = request.Session };
        }

        var answered = Answer(reply);
        var client = ConnectedClient.Named(request.ClientLabel, request.ClientName);

        if (answered is { Decision: AuditDecision.Granted, Release: Release granted })
        {
            // Copied out of the reply, so no value is kept for as long as its bridge may ask.
            var (entries, items, session, how) = (answered.Entries, answered.Items, answered.Session, AuditLog.Wire(answered.Method));
            List<(string Entry, string? Item)> given = [.. answered.Fields.Select(field => (field.Entry, field.Item))];

            Leaves(
                granted,
                connectionId,
                given: () => given.ForEach(field => Record(lifetime, [field.Entry], client, how, field.Item)),
                unsent: (method, reason) => RefusalOf(SetRefused(method, reason, entries) with { Items = items, Session = session }));
        }
        else if (reply.Decision == AuditDecision.Granted)
        {
            _environments?.Narrate?.Invoke($"refused a set for {client}: {_unrecordedNarration}");
        }

        // Too many values is said of the request alone, whatever the vault holds.
        return answered.Decision == AuditDecision.Denied && ToldInstead(asker, request.Exposure, answered.Method, isOfTheRequest: request.Items.Count > SetRequestRules.DefaultFields) is { } told
            ? SetRefused(NothingGiven.Method, told, []) with { Session = answered.Session, Recorded = answered.Recorded }
            : answered;
    }

    private static SetReply SetRefused(AuditMethod method, string reason, IReadOnlyList<string> entries) => new()
    {
        Decision = AuditDecision.Denied,
        Method = method,
        Reason = reason,
        Entries = entries,
    };

    /// <inheritdoc/>
    /// <remarks>Recorded under <c>keypaste agents</c>. A terminal proves no person agreed, so the person is asked first, and not at all while the rules are in use.</remarks>
    public async ValueTask<RulesChangeReply> StartOverAsync(StartOverRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return new RulesChangeReply(false, refusal.Reason);
        }

        var readable = _inner.TryRules(out _, out var problem);
        var ignored = readable ? _inner.RulesIgnored : problem;

        if (readable && ignored is null)
        {
            return RulesRefused(EveryAgent, AuditMethod.Failed, "this vault's agent rules are in use, so there is nothing to start over", lifetime);
        }

        var prompt = new TerminalEditPrompt
        {
            Command = $"{RequestRecords.RulesClient} start-over",
            Item = "All agents",
            Changes = ignored switch
            {
                SealedAgentRules.MayBeCopyText =>
                [
                    "this vault gets agent rules of its own",
                    "what its earlier rules block stays blocked; everything else starts at its default",
                    "a rules file already in their place is kept in keypaste's folder and isn't used",
                ],
                SealedAgentRules.LostIdentityText or SealedAgentRules.UnknownIdentityText =>
                [
                    "keypaste replaces the missing or damaged agents.id shared by the vaults in this keypaste folder",
                    ignored == SealedAgentRules.UnknownIdentityText
                        ? "this vault has no record of the old identity, so keypaste can't recover any Nevers. Set them again"
                        : "only the Nevers this vault can verify stay in force. Set any others again",
                    "the old files are kept in keypaste's folder",
                ],
                SealedAgentRules.MissingText =>
                [
                    "this vault's agent rules start over, since the ones it had are missing",
                    "only the Nevers this vault can verify stay in force. Set any others again",
                ],
                SealedAgentRules.NewerText =>
                [
                    "this vault's agent rules start over; the ones it has belong to a newer copy of this vault",
                    "what they block stays blocked; everything else starts at its default",
                    "the newer copy then asks about everything; open it instead to keep using its rules",
                    "the old rules file is kept in keypaste's folder and isn't used",
                ],
                _ =>
                [
                    "this vault's agent rules start over, since keypaste can't use the ones it has",
                    "only the Nevers this vault can verify stay in force. Set any others again",
                    "the old rules file is kept in keypaste's folder and isn't used",
                ],
            },
        };

        return await ConfirmAsync(prompt, lifetime, cancellationToken).ConfigureAwait(false) is { } refused
            ? RulesRefused(EveryAgent, refused.Method, refused.Reason, lifetime)
            : Changed(EveryAgent, (out string problem) => _inner.TryStartOver(ignored, out problem), AuditActor.Terminal, RequestRecords.RulesClient, AuditMethod.Prompt, out _);
    }

    /// <summary>What a change to all agents' rules is recorded as being about, as the app records it.</summary>
    public const string EveryAgent = "every agent";

    /// <summary>What a change for every tool with no name is recorded as being about.</summary>
    public const string EveryUnnamed = "every tool with no name";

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
            answer = await _editor.ConfirmAsync(prompt.Item, () => prompt, "make the change in the keypaste app", withdrawn.Token).ConfigureAwait(false);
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
        var said = RulesChangeReply.NotChanged(reason);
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
    public RulesChangeReply ChangeRules(string agent, Func<AgentRules, AgentRules> change, string surface, out string said)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(surface);

        return Changed(agent, (out string problem) => _inner.TryChangeRules(change, out problem), AuditActor.Person, surface, AuditMethod.RulesChanged, out said);
    }

    /// <summary>Lets any program that uses an agent's name have what is set for it, or no longer, for the person at this owner, and records which.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="isAny">Whether any program does.</param>
    /// <param name="surface">Where the person said so.</param>
    /// <returns>Whether it was made, and keypaste's words.</returns>
    public RulesChangeReply LetAnyProgram(string agent, bool isAny, string surface)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(surface);

        return Changed(
            agent,
            (out string problem) => _inner.TryChangeRules(rules => rules.LettingAnyProgram(agent, isAny), out problem),
            AuditActor.Person,
            surface,
            AuditMethod.RulesChanged,
            out _,
            isAny ? RequestRecords.IsAnyProgram : RequestRecords.IsNotAnyProgram);
    }

    /// <summary>Sets everything in this vault to Never for a name a program gives, connected or not, for the person at this owner, and records it. It answers no request.</summary>
    /// <param name="agent">The name.</param>
    /// <param name="surface">Where the person said so.</param>
    /// <returns>Whether it was made, and keypaste's words.</returns>
    public RulesChangeReply NeverLet(string agent, string surface)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(surface);

        return Changed(agent, (out string problem) => _inner.TryNeverLet(Who.Agent(agent), out problem), AuditActor.Person, surface, AuditMethod.RulesChanged, out _);
    }

    /// <summary>Sets everything in this vault to Never for every tool with no name, for the person at this owner, and records it. It answers no request, and no agent with a name is held by it.</summary>
    /// <param name="surface">Where the person said so.</param>
    /// <returns>Whether it was made, and keypaste's words.</returns>
    public RulesChangeReply NeverLetUnnamed(string surface)
    {
        ArgumentNullException.ThrowIfNull(surface);

        return Changed(EveryUnnamed, (out string problem) => _inner.TryNeverLet(Who.Unnamed, out problem), AuditActor.Person, surface, AuditMethod.RulesChanged, out _);
    }

    /// <summary>Settles for the person whether this vault moved here or is a copy, and records it.</summary>
    /// <param name="isMoved">Whether it moved, which keeps all its earlier rules; a copy keeps what they refuse.</param>
    /// <param name="surface">Where the person said so.</param>
    /// <returns>Whether it was made, and keypaste's words.</returns>
    public RulesChangeReply SettleMove(bool isMoved, string surface)
    {
        ArgumentNullException.ThrowIfNull(surface);

        return Changed(
            EveryAgent,
            (out string problem) => isMoved ? _inner.TryMoveRules(out problem) : _inner.TryStartOver(SealedAgentRules.MayBeCopyText, out problem),
            AuditActor.Person,
            surface,
            AuditMethod.RulesChanged,
            out _);
    }

    /// <summary>Where this vault was, while it may be a copy, as <see cref="VaultIdentity.Key"/> names that path, or null.</summary>
    public string? MovedFrom => _inner.RulesMovedFrom;

    private delegate bool RulesEdit(out string problem);

    /// <summary>Makes one change to the rules while the vault is unlocked and records it on its own line.</summary>
    private RulesChangeReply Changed(string agent, RulesEdit edit, AuditActor actor, string surface, AuditMethod granted, out string said, string done = "changed and sealed on this computer")
    {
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
                changed = edit(out said);
            }
            catch (ArgumentException refused)
            {
                said = refused.Message;
            }
        }

        said = changed ? done : RulesChangeReply.NotChanged(said);
        var recorded = _recorder.Recorded(RequestRecords.AccessChange(
            AuditClient.Of(actor, surface, CoreInfo.Version, null),
            agent,
            string.Empty,
            changed ? AuditDecision.Granted : AuditDecision.Denied,
            changed ? granted : lifetime is null ? AuditMethod.VaultLocked : AuditMethod.Failed,
            said,
            lifetime?.Id,
            _vault.Key));

        if (changed && !recorded)
        {
            RulesChangeUnrecorded?.Invoke(this, EventArgs.Empty);
        }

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
            return Live() is { } lifetime && _environments?.VaultFor(lifetime) is { } vault
                ? AuditNames.Read(lines, _vault.Key, item => _inner.ItemShown(InvariantUpper.Of(item)), place => place.NamedIn(vault), lifetime.RulesWrite.KeptAccessId(_vault.Key))
                : AuditNames.None;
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
            RequestRecords.Edit(client, request.Edit, reply.Decision, reply.Method, request.Session, VaultNamed(request.Vault), reply.Done?.Outcome == EditOutcome.Created, isTold: reply.Method == AuditMethod.Unchanged, tellsProject: reply.TellsProject);

        EditReply Answer(EditReply reply) => reply.Recorded ? reply : _recorder.Recorded(reply, LineOf(reply));

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var lifetime, out var refusal))
        {
            return Answer(new EditReply(AuditDecision.Denied, refusal.Method, refusal.Reason));
        }

        if (_editor is null)
        {
            return Answer(new EditReply(AuditDecision.Denied, AuditMethod.NoSession, IApproverHandler.TakesNoTerminalEdits));
        }

        async ValueTask<EditReply> Judge()
        {
            var waiting = lifetime.Waiting;
            using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, waiting);
            Withdrawals.AddOwner(waiting);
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

            return decided;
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
    /// Recorded under the client that asked, naming the place and never the value, as every agent request is. A save's line is
    /// written before the vault is saved, and a save that then fails writes a second line saying it was not made.
    /// </remarks>
    public async ValueTask<SaveReply> SaveAsync(SaveRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var client = AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel);
        var asked = AuditRequest.CurrentOrNew;

        AuditRecord LineOf(SaveReply told, string? seen = null)
        {
            var reply = Unfound.AsLogged(told);
            return NamingItem(RequestRecords.Save(client, seen is null ? request : request with { Reason = seen }, reply.Decision, reply.Method, reply.Replaced ? reply.Reason + RequestRecords.InPlaceOfAnother : reply.Reason, request.Session, VaultNamed(request.Vault)), reply.Item) with { Request = asked, Decided = reply.Decided };
        }

        SaveReply Answer(SaveReply reply, string? seen = null) => reply.Recorded ? reply : _recorder.Recorded(reply, LineOf(reply, seen));

        if (!TryAdmitAgent(request.Vault, request.Session, connectionId, request.ClientLabel, out var lifetime, out var asker, out var refusal))
        {
            return Answer(new SaveReply(AuditDecision.Denied, refusal.Method, refusal.Reason));
        }

        if (_saver is null)
        {
            return Answer(new SaveReply(AuditDecision.Denied, AuditMethod.NoSession, "this keypaste process does not save values agents ask for"));
        }

        static SaveReply Refused(AuditMethod method, string reason) => new(AuditDecision.Denied, method, reason);

        var finished = await FinishedLaterAsync(
            connectionId,
            ApproverProtocol.Encode(request with { Session = string.Empty, Reason = string.Empty, ClientName = null, ClientVersion = null, Waits = true }),
            request.Reason,
            request.Waits,
            DecidedAsync,
            (reason, seen) => Answer(Refused(AuditMethod.TimedOut, reason) with { Session = lifetime.Id }, seen),
            cancellationToken).ConfigureAwait(false);

        return finished.Decision == AuditDecision.Denied && ToldInstead(asker, request.Exposure, finished.Method) is { } told
            ? Refused(NothingGiven.Method, told) with { Session = finished.Session, Recorded = finished.Recorded }
            : finished;

        async ValueTask<SaveReply> DecidedAsync(CancellationToken stopped)
        {
            async ValueTask<SaveReply> Judge()
            {
                var waiting = lifetime.Waiting;
                using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(stopped, waiting);
                Withdrawals.AddOwner(waiting);

                return await Decided(
                    token => PastSwitchesAsync(
                        new SwitchesNeeded(asker, request.Exposure, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason)),
                        () => _saver.DecideAsync(request, asker, lifetime, _inner, made => _recorder.Recorded(LineOf(made)), waiting, token),
                        reply => Lacked(!request.ForProject, reply.Method, reply.Logged),
                        Refused,
                        token),
                    lifetime,
                    Refused,
                    waiting,
                    withdrawn.Token).ConfigureAwait(false);
            }

            var decided = await JudgedAsync(
                AgentOn(asker, request.ClientName),
                lifetime,
                Refused,
                reply => reply is { Method: AuditMethod.VaultChanged, Recorded: false },
                Judge,
                stopped).ConfigureAwait(false);

            return Answer(decided with { Session = lifetime.Id });
        }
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

        AuditRecord LineOf(SessionItemChanger.Decided told, string? seen = null)
        {
            var decided = Unfound.AsLogged(told);
            return RequestRecords.ItemChange(client, seen is null ? request : request with { Reason = seen }, decided.Reply.Decision, decided.Reply.Method, decided.Reply.Reason, decided.Resolved, decided.Item, request.Session, VaultNamed(request.Vault)) with { Request = asked, Decided = decided.By };
        }

        ItemChangeReply Answer(SessionItemChanger.Decided decided, string? seen = null) =>
            decided.Recorded ? decided.Reply with { Recorded = true }
            : decided.Unrecorded ? decided.Reply
            : _recorder.Recorded(decided.Reply, LineOf(decided, seen));

        if (!TryAdmitAgent(request.Vault, request.Session, connectionId, request.ClientLabel, out var lifetime, out var asker, out var refusal))
        {
            return Answer(new(new ItemChangeReply(AuditDecision.Denied, refusal.Method, refusal.Reason)));
        }

        if (_changer is null)
        {
            return Answer(new(new ItemChangeReply(AuditDecision.Denied, AuditMethod.NoSession, "this keypaste process does not change items agents ask about")));
        }

        static SessionItemChanger.Decided Refused(AuditMethod method, string reason) => new(new ItemChangeReply(AuditDecision.Denied, method, reason));

        var finished = await FinishedLaterAsync(
            connectionId,
            ApproverProtocol.Encode(request with { Session = string.Empty, Reason = string.Empty, ClientName = null, ClientVersion = null, Waits = true }),
            request.Reason,
            request.Waits,
            DecidedAsync,
            (reason, seen) => Answer(Refused(AuditMethod.TimedOut, reason) with { Reply = Refused(AuditMethod.TimedOut, reason).Reply with { Session = lifetime.Id } }, seen),
            cancellationToken).ConfigureAwait(false);

        return finished.Decision == AuditDecision.Denied && ToldInstead(asker, request.Exposure, finished.Method) is { } told
            ? Refused(NothingGiven.Method, told).Reply with { Session = finished.Session, Recorded = finished.Recorded }
            : finished;

        async ValueTask<ItemChangeReply> DecidedAsync(CancellationToken stopped)
        {
            async ValueTask<SessionItemChanger.Decided> Judge()
            {
                var waiting = lifetime.Waiting;
                using var withdrawn = CancellationTokenSource.CreateLinkedTokenSource(stopped, waiting);
                Withdrawals.AddOwner(waiting);

                return await Decided(
                    token => PastSwitchesAsync(
                        new SwitchesNeeded(asker, request.Exposure, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason)),
                        () => _changer.DecideAsync(request, asker, lifetime, _inner, made => _recorder.Recorded(LineOf(made)), waiting, token),
                        decided => Lacked(IsOutsideProjects(request.Entry), decided.Reply.Method, decided.Reply.Logged),
                        Refused,
                        token),
                    lifetime,
                    Refused,
                    waiting,
                    withdrawn.Token).ConfigureAwait(false);
            }

            var decided = await JudgedAsync(
                AgentOn(asker, request.ClientName),
                lifetime,
                Refused,
                judged => judged is { Reply.Method: AuditMethod.VaultChanged, Recorded: false },
                Judge,
                stopped).ConfigureAwait(false);

            return Answer(decided with { Reply = decided.Reply with { Session = lifetime.Id } });
        }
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
            request.TimeoutSeconds);

        var seen = request.Reason;

        AuditRecord LineOf(RunReply told)
        {
            var reply = Unfound.AsLogged(told);
            return RequestRecords.Run(
                AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel),
                asked with { Reason = seen },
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
            };
        }

        RunReply Answer(RunReply reply) => _recorder.Recorded(reply, LineOf(reply));

        if (!TryAdmitAgent(request.Vault, request.Session, connectionId, request.ClientLabel, out var admitted, out var asker, out var refusal))
        {
            return Answer(RunRefused(request, refusal.Method == AuditMethod.VaultLocked ? EnvOutcome.Locked : EnvOutcome.NoSession, refusal.Method, refusal.Reason));
        }

        // Before anybody is asked, as for one value.
        if (!AsksAgain(connectionId, alone: false) || NamesKeysTo(asker, request, connectionId))
        {
            return Answer(RunRefused(request, EnvOutcome.Invalid, AuditMethod.InvalidRequest, OlderSides.BridgeToRestart));
        }

        var client = ConnectedClient.Named(request.ClientLabel, request.ClientName);

        RunReply Unanswered(AuditMethod method, string reason) => RunRefused(request, OutcomeOf(method), method, reason);

        (var decided, seen) = await AnsweredLaterAsync(
            connectionId,
            ApproverProtocol.Encode(request with { Session = string.Empty, Reason = string.Empty, ClientName = null, ClientVersion = null, Waits = true }),
            request.Reason,
            request.Waits,
            () => JudgedAsync(
                AgentOn(asker, request.ClientName),
                admitted,
                Unanswered,
                reply => reply.Method == AuditMethod.VaultChanged,
                () => Decided(
                    async token =>
                    {
                        var run = await PastSwitchesAsync(
                            new SwitchesNeeded(asker, request.Exposure, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason)),
                            () => DecideRunAsync(request, asked, asker, admitted, token),
                            reply => Lacked(request.References?.Any(reference => reference.Parsed is EntryReference) == true, reply.Method, reply.Logged),
                            Unanswered,
                            token).ConfigureAwait(false);
                        EndPicks(run.Method);
                        return run;
                    },
                    admitted,
                    Unanswered,
                    CancellationToken.None,
                    cancellationToken),
                cancellationToken),
            Unanswered).ConfigureAwait(false);

        var delivered = Deliverable(asked, decided with { Session = request.Session });
        var answered = Answer(delivered);

        if (answered is { Set.Outcome: EnvOutcome.Resolved, Release: Release granted })
        {
            // Copied out of the reply, so no value is kept for as long as its bridge may ask.
            var stopped = answered.Stopped(AuditMethod.VaultLocked, string.Empty);
            var released = $"released {answered.Set.Variables.Count} variable(s) to {client} for `{EnvRequestRules.CommandLine(request.Command)}` once";

            Leaves(
                granted,
                connectionId,
                given: () =>
                {
                    Record(admitted, stopped.Entries, client, "run");
                    _environments?.Narrate?.Invoke(released);
                },
                unsent: (method, reason) => LineOf(stopped.Stopped(method, reason)));
        }
        else if (delivered.Set.Outcome == EnvOutcome.Resolved)
        {
            _environments?.Narrate?.Invoke($"refused a run for {client}: {_unrecordedNarration}");
        }

        if (answered.Set.Outcome == EnvOutcome.Resolved && !IsToldNames(asker, request.Exposure))
        {
            return answered with
            {
                NamesNothing = true,
                Expired = [],
                LeftOut = [],
                LeavesOut = answered.LeavesOut || answered.LeftOut.Count > 0,
                Reason = answered.LeftOut.Count > 0 ? answered.Reason.Replace(Without(answered.LeftOut), _withoutHidden, StringComparison.Ordinal) : answered.Reason,
            };
        }

        return answered.Set.Outcome != EnvOutcome.Resolved && ToldInstead(asker, request.Exposure, answered.Method) is { } told
            ? RunRefused(request, EnvOutcome.Declined, NothingGiven.Method, told) with { Session = answered.Session, Recorded = answered.Recorded }
            : answered;
    }

    // A variable's name goes with its value, so a bridge that prints each is given none that the tool didn't name itself.
    private bool NamesKeysTo(AskingAgent asker, RunRequest request, string connectionId) =>
        request is { Project: not null, Keys: null } && !(_attached.TryGetValue(connectionId, out var bridge) && bridge.HidesNames) && !IsToldNames(asker, request.Exposure);

    private async ValueTask<RunReply> DecideRunAsync(
        RunRequest request,
        RunArguments arguments,
        AskingAgent asker,
        SessionLifetime admitted,
        CancellationToken cancellationToken)
    {
        RunReply Refuse(EnvOutcome outcome, AuditMethod method, string reason, IReadOnlyList<string>? entries = null) =>
            RunRefused(request, outcome, method, reason, entries);

        // Why it is refused is for the person's log; the agent is told no more than that nothing was found.
        RunReply NotFound(LoggedAs why) => Unfound.Run(request, why);

        if (_environments is not { } environments)
        {
            return Refuse(EnvOutcome.NoSession, AuditMethod.NoSession, "the keypaste app with this vault open does not run commands for agents");
        }

        if ((RunRequestRules.Check(arguments) ?? RunRequestRules.CheckProgram(request.Program, request.Command)) is { } problem)
        {
            return Refuse(EnvOutcome.Invalid, AuditMethod.InvalidRequest, $"the request's {problem.Argument} {problem.Rule}");
        }

        var (allowed, unread) = await _inner.AccessAsync(asker, request.Exposure, cancellationToken).ConfigureAwait(false);

        if (allowed is not { } access)
        {
            if (unread!.Method == AuditMethod.Cancelled && !admitted.IsLive)
            {
                throw new OperationCanceledException("the vault locked");
            }

            environments.Narrate?.Invoke($"refused a run: {unread.Reason}");
            return Refuse(unread.Method == AuditMethod.VaultLocked ? EnvOutcome.NoSession : EnvOutcome.Unreadable, unread.Method, unread.Reason);
        }

        // Each key is judged in the environment the run is for; a run of references names none.
        var place = PlaceOf(access);

        AskedPlace? PlaceOf(AgentAccess by) => request.Project is { } project && request.References is null ? by.Linked.PlaceNamed(project, request.Profile) : null;

        // The environment one variable is asked for in, which for a run of references each reference to a project's key names.
        AskedPlace? AskedIn(string key) => place ?? (request.References?.FirstOrDefault(reference => string.Equals(reference.Name, key, StringComparison.Ordinal))?.Parsed is EnvReference named
            ? access.Linked.PlaceNamed(named.Project, named.Profile) : null);

        EnvReferenceDocument? document = null;

        if (request.References is { } references)
        {
            List<ReferenceLine> lines = [];

            foreach (var reference in references)
            {
                var parsed = _inner.Located(reference.Parsed);

                if (parsed is EntryReference { Entry: var named } && ReservedGroups.IsReserved(named.GroupPath))
                {
                    return NotFound(Unfound.Missing("a reference names a group keypaste keeps for itself"));
                }

                lines.Add(new ReferenceLine(reference.Name, parsed, null));
            }

            document = new EnvReferenceDocument(lines);
        }

        var answer = ApprovalAnswer.NoChannel;
        var refusedLately = string.Empty;
        IReadOnlyList<string> shown = [];
        IReadOnlyList<string> items = [];
        AuditDecider? decider = null;
        string? refused = null;
        LoggedAs? unfound = null;
        var refusedMethod = AuditMethod.InvalidRequest;
        DecidedRule? allowedBy = null;

        PersonsYes? yes = null;
        Func<Standing> standing = () => Standing.Asked;
        var isDecidedAgain = false;
        string? typedLine = null;

        // A whole environment goes without the variables agents may not use, which the agent and the person are told by name; a variable
        // the agent names itself is refused instead.
        var wanted = request.Keys;
        IReadOnlyList<string> leftOut = [];
        IReadOnlyList<string> untold = [];

        // Once the person answered, the same is judged again by the rules as they are then; what the vault holds the resolver reads again.
        async ValueTask<bool> Confirm(EnvPreview preview, CancellationToken withdrawn)
        {
            while (true)
            {
                if (await JudgeRunAsync(preview, withdrawn).ConfigureAwait(false) is { } settled)
                {
                    return settled;
                }

                if (!_inner.TryAccess(asker, request.Exposure, out var now, out var gone))
                {
                    (refused, refusedMethod) = (gone.Reason, gone.Method);
                    return false;
                }

                (access, place) = (now, PlaceOf(now));
            }
        }

        // Null once the person allowed it, for what they allowed to be judged as it is now.
        async ValueTask<bool?> JudgeRunAsync(EnvPreview preview, CancellationToken withdrawn)
        {
            var entries = EntriesOf(preview);

            if (entries.Count == 0)
            {
                (refused, refusedMethod) = ("the environment has no keys for a command to use", AuditMethod.InvalidRequest);
                return false;
            }

            var perKey = entries.Select(entry => EntryName.Shown(entry.Name)).ToList();
            List<string> named = [.. perKey.Distinct(StringComparer.Ordinal)];
            var recordable = AuditedLength(named) <= MaximumAgentRunEntriesBytes;

            // A reply carries only entries its line can hold, so a refusal of a larger set is still recorded.
            shown = recordable ? named : [];
            items = recordable ? [.. preview.Sources.Select(source => source.Item).OfType<string>().Distinct(StringComparer.Ordinal)] : [];

            // What the agent can see first, so a set outside it is refused as out of scope whatever its size (T-4).
            // A File variable is reached as its project's variable is, by its own name.
            foreach (var (index, (name, field)) in entries.Index())
            {
                if (!access.Permits(name, _inner.Tags(name), RequestSubject.Parse(field).Name, AskedIn(preview.Keys[index])))
                {
                    unfound = access.WhyUnseen(name, _inner.Tags(name), RequestSubject.OfField(RequestSubject.Parse(field).Name), AskedIn(preview.Keys[index]));
                    return false;
                }
            }

            if (RunRequestRules.NameProblem(preview.Keys) is { } names)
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
            // A variable whose value is a reference is decided as itself and as its source, which the agent must see too, and its line names both fields.
            List<(EntryName Name, string Field, DecidedRule Decided)> decisions = [];
            List<DecidedRule> deciding = [];
            List<AskedKey> keys = [];
            var exposure = CommandExposure.Judge(request.Command, preview.Keys);

            foreach (var (index, (name, field)) in entries.Index())
            {
                var at = AskedIn(preview.Keys[index]);

                // A File variable is an attachment, which no reference names.
                if (RequestSubject.Parse(field) is { IsAttachment: true } file)
                {
                    var decidedFile = DecidedFor(name, field, null, at);
                    decisions.Add((name, field, decidedFile));
                    keys.AddRange(_inner.KeysOf(access, name, file, decidedFile, at, preview.Keys[index]));
                    continue;
                }

                _inner.Follow(name, field, out var source, out var broken);

                if (broken is not null)
                {
                    unfound = _inner.WhyBroken(name, field, broken);
                    _environments?.Narrate?.Invoke($"refused a run: {unfound.Reason}");
                    return false;
                }

                if (source is not null && !_inner.Reaches(access, source))
                {
                    unfound = _inner.WhyUnreached(access, name, field, source);
                    return false;
                }

                var decided = DecidedFor(name, field, source, at);
                decisions.Add((name, source is null ? field : $"{field} → {source.Shown}", decided));
                keys.AddRange(_inner.KeysOf(access, name, field, decided, at, preview.Keys[index]));
                keys.AddRange(source is null ? [] : _inner.KeysOf(access, source, decided));
            }

            typedLine = string.Join("; ", decisions.Select(entry => $"{entry.Field} {entry.Decided.Named}").Distinct(StringComparer.Ordinal));

            if (decisions.FirstOrDefault(entry => entry.Decided.Rule == AccessRule.Block) is { Decided.Rule: AccessRule.Block } blocked)
            {
                (refused, refusedMethod) = ($"a variable of the set is blocked: {ApproverHandler.Blocked(blocked.Decided)}", AuditMethod.Blocked);
                decider = AuditDeciders.Of(blocked.Decided);

                // What the person set to Never the agent isn't told of, so it reads as a key that isn't there.
                unfound = blocked.Decided.IsOutOfSight ? access.WhyUnseen(blocked.Name, _inner.Tags(blocked.Name), blocked.Decided.Asked!)
                    : blocked.Decided.Level == RuleLevel.Rule ? new LoggedAs(refusedMethod, refused) { Entries = shown, Items = items, Decided = decider }
                    : null;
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
                "run\0" + asker.ConnectionId,
                .. entries.Select(entry => _inner.CooldownKey(entry.Name, RequestSubject.Parse(entry.Field))).Distinct(StringComparer.Ordinal),
            ];

            var question = _inner.Question(access, AskedFor.Command, keys, new Approval.Requester(request.ClientName, request.ClientLabel, request.Reason));
            question = question with { Ask = question.Ask with { What = EnvRequestRules.CommandLine(request.Command), Exposure = exposure, Folder = HomeFolder.Shorten(request.Directory), TimeLimit = request.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null }, Standing = _inner.StandingOf(access, now => Stands(now, PlaceOf(now))), DecidedBy = AgentQuestion.SettingsOf(deciding), IsReadingOff = deciding.Exists(each => each.IsReadingOff) };
            standing = question.Standing;

            if (yes is not null && yes.Question.IsSame(question))
            {
                return true;
            }

            yes = null;

            // Another run refused a moment ago holds this one back, whatever is allowed since.
            if (decisions.TrueForAll(each => each.Decided.Rule == AccessRule.Allow) && !cooldownKeys.Any(environments.Gate.IsInCooldown))
            {
                allowedBy = decisions[0].Decided;
                return true;
            }

            var said = await environments.Gate.AskAsync(cooldownKeys, question, withdrawn, asker.Key).ConfigureAwait(false);
            answer = said.Answer;
            refusedLately = answer == ApprovalAnswer.Cooldown ? environments.Gate.RefusedLately(cooldownKeys) : string.Empty;

            // A withdrawn question is not a refusal: the resolver tells a lock from a hang-up. The lock may end the card before it reaches this wait.
            if (withdrawn.IsCancellationRequested || Withdrawals.ByOwner)
            {
                throw new OperationCanceledException(withdrawn);
            }

            isDecidedAgain = answer == ApprovalAnswer.SettingsChanged;

            if (!said.Allows)
            {
                return false;
            }

            yes = new PersonsYes(question, said);
            return null;

            DecidedRule DecidedFor(EntryName name, string field, ReferenceSource? source, AskedPlace? at)
            {
                var holding = _inner.DecideInCommand(access, exposure, name, field, source, at);
                deciding.AddRange(holding);
                return holding[0];
            }

            // A whole environment goes on without a variable it can't use any more, which is another question.
            Standing Stands(AgentAccess now, AskedPlace? at)
            {
                List<DecidedRule> decided = [];

                foreach (var (index, (name, field)) in entries.Index())
                {
                    var subject = RequestSubject.Parse(field);
                    var there = request.References is null ? at : AskedIn(preview.Keys[index]);

                    if (!now.Permits(name, _inner.Tags(name), subject.Name, there))
                    {
                        return Standing.Refused(now.WhyUnseen(name, _inner.Tags(name), RequestSubject.OfField(subject.Name), there));
                    }

                    ReferenceSource? source = null;

                    if (!subject.IsAttachment)
                    {
                        _inner.Follow(name, field, out source, out _);
                    }

                    if (source is not null && !_inner.Reaches(now, source))
                    {
                        return Standing.Refused(_inner.WhyUnreached(now, name, field, source));
                    }

                    decided.Add(_inner.DecideInCommand(now, exposure, name, field, source, there)[0]);
                }

                var standing = Standing.Of(decided);
                return standing.As == StandsAs.Refused && request.Keys is null && request.References is null && decided.Exists(each => each.Rule != AccessRule.Block) ? standing with { As = StandsAs.AskedOtherwise } : standing;
            }
        }

        var picks = PicksOf(admitted);
        var resolver = new SessionEnvResolver(
            () => ReferenceEquals(Live(), admitted) ? admitted : null,
            environments.VaultFor,
            environments.Clock)
        {
            UsesExpired = true,
            Picked = clash => picks.For(clash) ?? AlwaysPicked(access, clash, access.Linked.PlaceNamed(clash.Project, clash.Stage)),
        };

        if (document is null && request.Keys is null && environments.VaultFor(admitted) is { } holding)
        {
            var held = EnvResolution.SourcesOf(holding, request.Project!, request.Profile);
            leftOut = [.. held.Where(IsWithheld).Select(source => source.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

            // With every one of them blocked, the run is refused as one that named them, and so is one keeping a name that differs from
            // a blocked one only in case: Windows holds one variable for both, so leaving one out would take the other.
            if (leftOut.Count > 0
                && held.Select(source => source.Key).Except(leftOut, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() is { Count: > 0 } rest
                && !rest.Intersect(leftOut, StringComparer.OrdinalIgnoreCase).Any())
            {
                wanted = rest;
            }
            else
            {
                leftOut = [];
            }

            untold = [.. leftOut.Intersect(held.Where(IsHidden).Select(source => source.Key), StringComparer.Ordinal)];
        }

        List<EnvSource> SourcesOf(Vault holding) =>
            [.. EnvResolution.SourcesOf(holding, request.Project!, request.Profile).Where(source => request.Keys is not { } chosen || chosen.Contains(source.Key, StringComparer.Ordinal))];

        bool IsInView(EnvSource variable) =>
            access.Permits(variable.HeldBy, _inner.Tags(variable.HeldBy), RequestSubject.Parse(variable.Field).Name, AskedIn(variable.Key));

        LoggedAs WhyNotInView(IEnumerable<EnvSource> variables) =>
            variables.Where(variable => !IsInView(variable)).Select(variable => access.WhyUnseen(variable.HeldBy, _inner.Tags(variable.HeldBy), RequestSubject.Parse(variable.Field), AskedIn(variable.Key))).First();

        // One the person set to Never the agent isn't told of, so the environment goes without it and only says that it does.
        bool IsHidden(EnvSource variable) => access.IsHiddenByNever(variable.HeldBy, _inner.Tags(variable.HeldBy), RequestSubject.Parse(variable.Field).Name);

        // A variable the bridge doesn't reach is left in, so the run is refused as out of scope and names nothing to the agent (T-4).
        bool IsWithheld(EnvSource variable)
        {
            if (!IsInView(variable))
            {
                return IsHidden(variable);
            }

            var subject = RequestSubject.Parse(variable.Field);

            if (subject.IsAttachment)
            {
                return IsKeptBack(_inner.Decide(access, AskedFor.Command, variable.HeldBy, subject, place));
            }

            _inner.Follow(variable.HeldBy, variable.Field, out var source, out var broken);

            return broken is null && IsKeptBack(source is null
                ? _inner.DecideVariable(access, AskedFor.Command, variable.HeldBy, variable.Field, place)
                : _inner.DecideReference(access, AskedFor.Command, variable.HeldBy, variable.Field, source, place));
        }

        static bool IsKeptBack(DecidedRule decided) => (decided.Rule == AccessRule.Block && !decided.IsOutOfSight) || !FieldRelease.ReachesRun(decided.Type);

        // Each reading's own, since a reload after one is no reason to stop what was read again.
        Release? release = null;
        var resolved = await ResolveAsync().ConfigureAwait(false);

        // What was allowed changed while the card was up: read again, and asked again unless the same would still leave.
        async ValueTask<EnvResolved> ResolveAsync()
        {
            while (true)
            {
                release = new Release(admitted, admitted.Waiting) { Stops = () => standing().Stops };
                var set = document is not null
                    ? await resolver.ResolveReferencesAsync(document, Confirm, cancellationToken).ConfigureAwait(false)
                    : await resolver.ResolveAsync(request.Project!, request.Profile, wanted, Confirm, cancellationToken).ConfigureAwait(false);

                if (set.Outcome != EnvOutcome.ChangedWhileAsked || yes is null || !admitted.IsLive || cancellationToken.IsCancellationRequested)
                {
                    return set;
                }
            }
        }

        // A variable on two items with different values is the person's to pick, never the agent's; the run waits on it and is read again.
        if (resolved.LacksPicksAlone && environments.VaultFor(admitted) is { } clashing)
        {
            // What the agent can see first, as for a run that is asked, so neither the person nor the agent is told of anything else (T-4).
            if (!resolved.Clashes.SelectMany(clash => clash.Holders).Select(holder => holder.Source).Concat(document is null ? SourcesOf(clashing) : []).All(IsInView))
            {
                return NotFound(WhyNotInView(resolved.Clashes.SelectMany(clash => clash.Holders).Select(holder => holder.Source).Concat(document is null ? SourcesOf(clashing) : [])));
            }

            if (resolved.Clashes.SelectMany(clash => clash.Holders).Any(holder => IsWithheld(holder.Source)))
            {
                return Refuse(EnvOutcome.Declined, AuditMethod.Blocked, "a variable of the set is blocked for this agent");
            }

            if (await AskClashesAsync(
                resolved.Clashes,
                picks,
                request,
                access,
                "run\0" + asker.ConnectionId,
                asker.Key,
                AuditClient.Of(AuditActor.Agent, request.ClientName, request.ClientVersion, request.ClientLabel),
                admitted,
                environments,
                cancellationToken).ConfigureAwait(false) is { } pickRefused)
            {
                if (pickRefused.Answer == ApprovalAnswer.SettingsChanged)
                {
                    return await DecideRunAsync(request, arguments, asker, admitted, cancellationToken).ConfigureAwait(false);
                }

                return Refuse(EnvOutcome.Declined, pickRefused.Method, pickRefused.Reason, shown) with { Items = items };
            }

            // The rules can have changed while the person picked.
            if (!_inner.TryAccess(asker, request.Exposure, out var now, out var gone))
            {
                return Refuse(EnvOutcome.Declined, gone.Method, gone.Reason);
            }

            (access, place) = (now, PlaceOf(now));
            resolved = await ResolveAsync().ConfigureAwait(false);
        }

        if (isDecidedAgain)
        {
            return await DecideRunAsync(request, arguments, asker, admitted, cancellationToken).ConfigureAwait(false);
        }

        if (resolved.Outcome == EnvOutcome.Resolved)
        {
            var how = allowedBy is { } by ? $"run without asking: the person {SettingWords.Decided(by)}"
                : "a person approved this one run";
            var method = allowedBy is null ? AuditMethod.Prompt : AuditMethod.Allowed;
            IReadOnlyList<string> told = [.. leftOut.Except(untold, StringComparer.Ordinal)];

            return new RunReply(resolved, method, how + Without(told) + (untold.Count > 0 ? _withoutHidden : string.Empty))
            {
                LeftOut = told,
                LeavesOut = untold.Count > 0,
                Decided = allowedBy is { } settled ? AuditDeciders.Of(settled) : null,
                Logged = untold.Count > 0 ? new LoggedAs(method, how + Without(leftOut)) { Entries = shown, Items = items, Decided = allowedBy is { } rule ? AuditDeciders.Of(rule) : null } : null,
                Expired = [.. resolved.Preview.Sources.Where(source => source.Expired is not null).Select(source => source.Key)],
                Entries = shown,
                Items = items,
                Typed = typedLine,
                Release = release,
                HandOver = release!.Id,
            };
        }

        if (unfound is not null)
        {
            return NotFound(unfound) with { Typed = typedLine };
        }

        if (refused is not null)
        {
            return Refuse(EnvOutcome.Declined, refusedMethod, refused, shown) with { Items = items, Typed = typedLine, Decided = decider };
        }

        // Refused before anybody could be asked, such as for a type no run takes: the reason names only what this agent can see (T-4).
        if (resolved.Outcome == EnvOutcome.Unusable && document is null && environments.VaultFor(admitted) is { } open)
        {
            var sources = SourcesOf(open);

            if (!sources.All(IsInView))
            {
                return NotFound(WhyNotInView(sources));
            }

            if (sources.Any(IsWithheld))
            {
                return Refuse(EnvOutcome.Declined, AuditMethod.Blocked, resolved.Refusal);
            }
        }

        var reason = resolved.Outcome == EnvOutcome.Declined ? answer == ApprovalAnswer.Cooldown ? refusedLately : Declined(answer) : resolved.Refusal;
        var outcomeMethod = resolved.Outcome == EnvOutcome.Declined ? answer.ToAuditMethod() : MethodOf(resolved.Outcome);

        return outcomeMethod == AuditMethod.OutOfScope ? NotFound(Unfound.Missing(reason) with { Entries = shown, Items = items })
            : new RunReply(resolved, outcomeMethod, reason) { Entries = shown, Items = items, Typed = typedLine };
    }

    private const string _withoutHidden = ", without what agents may not use";

    private static string Without(IReadOnlyList<string> leftOut) =>
        leftOut.Count == 0 ? string.Empty : $", without {string.Join(", ", leftOut)}, which agents may not use";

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
    internal static (AuditMethod Method, string Reason) WithdrawnBy(SessionLifetime lifetime, string before) =>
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

    /// <summary>The most bytes an agent's run line's <c>entries</c> may take, because its reply carries them back to the bridge in one ordinary frame.</summary>
    public const int MaximumAgentRunEntriesBytes = 2048;

    /// <summary>The entry and field behind each name a run would inject, in the preview's order.</summary>
    private static List<(EntryName Name, string Field)> EntriesOf(EnvPreview preview) =>
    [
        .. preview.Keys.Select(key => preview.Sources.FirstOrDefault(source => string.Equals(source.Key, key, StringComparison.Ordinal)) is { } source
            ? (source.HeldBy, source.Field)
            : (new EntryName(string.Empty, key), key)),
    ];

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
            cancellationToken,
            new BrowserWait(BrowserAct.List, request.Pairing, request.Url)).ConfigureAwait(false);

        return reply.Outcome == BrowserOutcome.Done ? reply : reply with { Names = [] };
    }

    /// <inheritdoc/>
    /// <remarks>The login leaves through the reply's <see cref="BrowserFillReply.Release"/>, only while the unlock the request was admitted to and its own vault's stand.</remarks>
    public async ValueTask<BrowserFillReply> ReleaseBrowserAsync(BrowserReleaseRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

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
            cancellationToken,
            new BrowserWait(BrowserAct.Fill, request.Pairing, request.Url, request.Uuid)).ConfigureAwait(false);

        return reply.Outcome == BrowserOutcome.Done ? reply : reply with { Logins = [] };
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
            cancellationToken,
            request.Window is null ? new BrowserWait(BrowserAct.Generate, request.Pairing, request.Url) : null).ConfigureAwait(false);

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
            cancellationToken,
            new BrowserWait(ActOf(request.Write), request.Pairing, request.Url, request.Uuid)).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>It waits for no reload, since a vault that differs from its file is one keypaste can't say anything of.</remarks>
    public async ValueTask<BrowserHasCodeReply> HasCodeBrowserAsync(BrowserHasCodeRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!IsBoundTo(connectionId, request.Pairing))
        {
            return new BrowserHasCodeReply(BrowserOutcome.NotPaired, _unbound);
        }

        return await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.HasCodeAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserHasCodeReply(outcome, reason),
            cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>The code leaves through the reply's <see cref="BrowserCodeReply.Release"/>, only while the unlock the request was admitted to and its own vault's stand.</remarks>
    public async ValueTask<BrowserCodeReply> CodeBrowserAsync(BrowserCodeRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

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
            cancellationToken,
            new BrowserWait(BrowserAct.Code, request.Pairing, request.Url, request.Uuid)).ConfigureAwait(false);

        return reply.Outcome == BrowserOutcome.Done ? reply : reply with { Code = string.Empty };
    }

    /// <inheritdoc/>
    public async ValueTask<BrowserNeverSitesReply> NeverSitesBrowserAsync(BrowserNeverSitesRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        if (!IsBoundTo(connectionId, request.Pairing))
        {
            return new BrowserNeverSitesReply(BrowserOutcome.NotPaired, _unbound);
        }

        return await DecideBrowserAsync(
            request.Vault,
            request.Session,
            connectionId,
            (browsers, browser, token) => browsers.NeverSitesAsync(request, browser, connectionId, token),
            static (outcome, reason) => new BrowserNeverSitesReply(outcome, reason),
            cancellationToken).ConfigureAwait(false);
    }

    private const string _unbound = "this connection has proved no pairing of that name; check it first";

    /// <summary>Whether a browser's connection is bound to the pairing a list or release names, as only a check or a pairing on it binds one.</summary>
    private bool IsBoundTo(string connectionId, string pairing) =>
        !_attached.TryGetValue(connectionId, out var attachment)
        || attachment.Browser is null
        || string.Equals(attachment.Pairing, pairing, StringComparison.Ordinal);

    /// <summary>
    /// Admits a browser's pairing, pairing check, list, release or show on a browser's attachment to the live session and has
    /// <see cref="_browsers"/> decide it, withdrawn by a lock or a reload as a person's question is. One that reads or writes the vault carries
    /// <paramref name="waits"/> and waits for a reload first; a check, a show and a lock read no item, and a page's has-code question can go unanswered, so those are answered at once.
    /// One a reload overtakes after that wait is refused, not judged again as <see cref="JudgedAsync"/> does, since its decision is
    /// recorded as it is made and a one-time code or a continued fill is spent by it.
    /// </summary>
    private async ValueTask<T> DecideBrowserAsync<T>(
        string vault,
        string session,
        string connectionId,
        Func<IBrowserRequests, BrowserIdentity, CancellationToken, ValueTask<T>> decide,
        Func<BrowserOutcome, string, T> refused,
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
    internal static BrowserOutcome BrowserRefusal(AuditMethod method) =>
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

        _attached.TryRemove(connectionId, out var gone);
        _handingOver.TryRemove(connectionId, out _);

        // A bridge's questions end with the last of its connections.
        var askedBy = gone?.AskedBy ?? connectionId;

        if (!_attached.Values.Any(attached => attached.AskedBy == askedBy))
        {
            _environments?.Gate.EndOpen(askedBy);
        }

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

    /// <summary>The vault a request refused at admission is recorded against: this one, only when the request named it.</summary>
    private string? VaultNamed(string vault) => _vault.Names(vault) ? _vault.Key : null;

    private static string Declined(ApprovalAnswer answer) => answer switch
    {
        ApprovalAnswer.Denied => "the person asked said no",
        ApprovalAnswer.TimedOut => "nobody answered the prompt in time",
        ApprovalAnswer.AskedOnly => NotAnsweredYet,
        ApprovalAnswer.Busy => "another request is waiting for an answer; ask again once it has one",
        ApprovalAnswer.Cancelled => ApprovalAnswers.StoppedWaiting,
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
            attachment.HasAsked = true;
            return true;
        }

        lifetime = null;
        return false;
    }

    /// <summary>Admits an agent's request, which gives the very name its connection attached with, and says who asks.</summary>
    private bool TryAdmitAgent(
        string vault,
        string session,
        string connectionId,
        string? label,
        [NotNullWhen(true)] out SessionLifetime? lifetime,
        [NotNullWhen(true)] out AskingAgent? asker,
        out (AuditMethod Method, string Reason) refusal)
    {
        asker = null;

        if (!TryAdmit(vault, session, connectionId, out lifetime, out refusal))
        {
            return false;
        }

        if (!_attached.TryGetValue(connectionId, out var attachment) || !string.Equals(attachment.Client?.Label, label, StringComparison.Ordinal))
        {
            (lifetime, refusal) = (null, (AuditMethod.InvalidRequest, "the request gives another name than its connection"));
            return false;
        }

        asker = attachment.Asking;
        return true;
    }

    /// <summary>
    /// What a refused program reads in place of why: the one refusal wherever why depends on what the vault holds or on the person's no. One that is told no names
    /// reads it while nobody has answered too, since a question to the person says that the name is right. Null where it reads why.
    /// </summary>
    private string? ToldInstead(AskingAgent asker, IReadOnlyList<string> exposure, AuditMethod method, bool isOfTheRequest = false)
    {
        if (method is AuditMethod.VaultLocked or AuditMethod.VaultChanged or AuditMethod.NoSession or AuditMethod.Failed or AuditMethod.Undeliverable or AuditMethod.Cancelled
            || (isOfTheRequest && method == AuditMethod.InvalidRequest))
        {
            return null;
        }

        return NothingGiven.Covers(method) || !IsToldNames(asker, exposure) ? NothingGiven.Reason : null;
    }

    private bool IsToldNames(AskingAgent asker, IReadOnlyList<string> exposure) =>
        _inner.TryAccess(asker, exposure, out var access, out _) && access.IsToldNames;

    // The run is taken only for the very program found at the bridge's input, and only while the system says that it goes on.
    private AskingAgent AskingOn(AttachRequest request, string connectionId)
    {
        var asker = PipeCaller.Current?.Asker;
        var run = PipeCaller.CurrentRun is { } named && asker?.Pid == named.Pid && Runs.IsLive(named) ? named : null;
        var label = request.Client?.Label;

        return new AskingAgent(label, connectionId)
        {
            Maker = Runs.MakerOf(label, run, AgentMaker.Of(label, asker)),
            Run = run,
            Program = asker?.Path,
            Folder = request.Client?.Folder,
        };
    }

    // A program another maker signed is no run of the tool. One the system says nothing of may be any, so beside it no run is the only one.
    private ConnectedRuns RunsOf(string agent)
    {
        List<InputPeer?> runs =
        [
            .. _attached.Values
                .Where(attached => attached.Asking.Name == agent && attached.Asking.Maker.Check != MakerCheck.Differs && attached.Session == Live()?.Id)
                .Select(attached => attached.Asking.Run).Distinct().Where(run => run is null || Runs.IsLive(run)),
        ];
        return new ConnectedRuns(runs is [var only] ? only : null, runs.Count);
    }

    /// <summary>What an agent's page says of which program its settings are for, read now.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <returns>It, or null for one that isn't connected in this vault, and where the rules can't be read.</returns>
    public AgentStanding? StandingOf(string agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        return _inner.TryRules(out var rules, out _) ? _inner.StandingOf(rules, agent) : null;
    }

    private void OnToolAnswered(object? sender, ToolAnswered answered)
    {
        var recorded = _recorder.Recorded(RequestRecords.AccessChange(
            AuditClient.Of(AuditActor.Person, "keypaste", CoreInfo.Version, null),
            answered.Agent,
            string.Empty,
            answered.Problem is null ? AuditDecision.Granted : AuditDecision.Denied,
            answered.Problem is null ? AuditMethod.RulesChanged : AuditMethod.Failed,
            (answered.IsTheirs ? RequestRecords.IsStillTheirs : RequestRecords.IsNotTheirs) + (answered.Problem is { } problem ? $", which was not kept: {problem}" : string.Empty),
            Live()?.Id,
            _vault.Key));

        if (!recorded && answered.Problem is null)
        {
            RulesChangeUnrecorded?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>One attached connection: what it named, when it attached, who it says it serves and when it last asked.</summary>
    private sealed class Attachment(string vault, string session, AttachClient? client, DateTimeOffset attachedAt)
    {
        private long _lastRequestTicks;
        private bool _hasAsked;
        private string? _pairing;

        internal string Vault { get; } = vault;

        internal string Session { get; } = session;

        internal AttachClient? Client { get; } = client;

        internal DateTimeOffset AttachedAt { get; } = attachedAt;

        internal IReadOnlyList<string> Exposure { get; init; } = [];

        /// <summary>What the connections of its bridge have in common, or null when it said nothing.</summary>
        internal string? Bridge { get; init; }

        /// <summary>Who its requests are decided as.</summary>
        internal required AskingAgent Asking { get; init; }

        /// <summary>What the questions it leaves open are kept under: its bridge, whose other connections may collect the answer while the same program asks, or itself.</summary>
        internal string AskedBy => Bridge is { } bridge ? $"{OfBridge(bridge)}\0{Asking.Proof}" : Asking.ConnectionId;

        /// <summary>How long the call it attached for had already waited for the unlock.</summary>
        internal TimeSpan Waited { get; init; }

        /// <summary>The KeePassXC-Browser build a browser's attachment named, or null for any other attachment.</summary>
        internal BrowserIdentity? Browser { get; init; }

        /// <summary>Whether its bridge asks again before its agent gets a value.</summary>
        internal bool HandsOver { get; init; }

        /// <summary>Whether its bridge asks that about a set and a run too.</summary>
        internal bool HandsOverAll { get; init; }

        /// <summary>Whether its bridge names no variable of a run to a tool that is told no names.</summary>
        internal bool HidesNames { get; init; }

        /// <summary>The pairing the last check or pairing on a browser's connection proved, or null.</summary>
        internal string? Pairing
        {
            get => Volatile.Read(ref _pairing);
            set => Volatile.Write(ref _pairing, value);
        }

        internal bool HasAsked
        {
            get => Volatile.Read(ref _hasAsked);
            set => Volatile.Write(ref _hasAsked, value);
        }

        internal DateTimeOffset LastRequestAt
        {
            get => new(Interlocked.Read(ref _lastRequestTicks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _lastRequestTicks, value.UtcTicks);
        }
    }
}
