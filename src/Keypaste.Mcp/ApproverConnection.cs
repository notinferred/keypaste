using Keypaste.Core.Approval;
using Keypaste.Core.Ownership;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Mcp;

/// <summary>What became of an exchange, beyond whether it produced a reply.</summary>
/// <remarks>
/// <see cref="Busy"/> is neither a failure nor an absent approver: it is keypaste declining to stack
/// another request behind the ones a person has not answered yet.
/// </remarks>
internal enum ApproverOutcome
{
    /// <summary>The approver answered. The reply is not null.</summary>
    Answered = 0,

    /// <summary>No approver could be reached at all. The refusal for this names the command to run.</summary>
    Unreachable = 1,

    /// <summary>One was reached and the exchange failed.</summary>
    Failed = 2,

    /// <summary>
    /// Every lane this bridge may open was already carrying an exchange, so this one was refused rather than queued.
    /// </summary>
    Busy = 3,

    /// <summary>The process that answered would not attach this bridge to a session. The refusal
    /// says why.</summary>
    Refused = 4,

    /// <summary>No vault was configured, so there was nothing to name when attaching.</summary>
    NoVault = 5,

    /// <summary>
    /// The app recorded a refusal on the unlock screen. A cancellation can have this outcome without an approver reply.
    /// </summary>
    StayedLocked = 6,

    /// <summary>The app was open with the vault locked and would hold no more requests: nothing was recorded, and the agent is told to ask again once it is unlocked.</summary>
    LockedFull = 7,

    /// <summary>keypaste was closed, and the app the bridge started for the request failed to start or to open at the vault's unlock in time: nothing was sent, and the agent is refused as with no app.</summary>
    NotStarted = 8,

    /// <summary>The app could not record the wait's refusal. The bridge must record the failure.</summary>
    Unrecorded = 9,

    /// <summary>The app was still recording the refusal when the bridge stopped waiting.</summary>
    Recording = 10,

    /// <summary>An app is there and this bridge could not reach it: nothing was sent, held or started, and whether it has the vault open is unknown.</summary>
    OutOfReach = 11,
}

/// <summary>What an exchange produced.</summary>
/// <typeparam name="T">The reply's type.</typeparam>
/// <param name="Reply">The owner's reply, when it answered.</param>
/// <param name="Outcome">What became of the exchange.</param>
/// <param name="Refusal">Why the owner would not attach this bridge, when it would not.</param>
internal readonly record struct Exchange<T>(T? Reply, ApproverOutcome Outcome, AttachReply? Refusal = null)
    where T : class
{
    /// <summary>For a reply that gives a value, what asks the owner again before the agent gets it; otherwise null.</summary>
    public HandOver? HandOver { get; init; }

    /// <summary>The reply and the outcome, for a caller with no use for the refusal.</summary>
    /// <param name="reply">The owner's reply, when it answered.</param>
    /// <param name="outcome">What became of the exchange.</param>
    public void Deconstruct(out T? reply, out ApproverOutcome outcome)
    {
        reply = Reply;
        outcome = Outcome;
    }
}

/// <summary>
/// The bridge's link to the process holding its vault: connects on demand, attaches before every
/// request, and reconnects once when the owner has been restarted underneath it.
/// </summary>
/// <remarks>
/// <para>
/// Connecting lazily rather than at startup is deliberate. The bridge is spawned by an MCP client
/// at the client's convenience, often long before anybody starts an approver, and refusing to start
/// without one would make keypaste look broken in the client's log rather than saying so in an
/// answer an agent can act on. The audit log is a startup precondition; an approver is not.
/// </para>
/// <para>
/// <b>Reachable and unreachable are different answers.</b> "No approver is running" is something a
/// person can fix in five seconds, and the refusal for it names the command. "The approver was
/// there and the exchange failed" is not, and says so instead. Collapsing the two would make the
/// common case unactionable.
/// </para>
/// <para>
/// <b>Attaching precedes every request</b>, so a connection left idle across a lock learns of the
/// new session before it sends anything. A listing whose reply was lost is retried with the session
/// it was first sent under, never a later one: the owner refuses it rather than answer it from an
/// unlock that happened after it was asked. Nothing that can ask a person is sent twice.
/// </para>
/// <para>
/// <b>Every exchange is bounded.</b> It is withdrawn when the client gives up, when the client closes
/// the bridge's standard input, and once the longest wait a person could take to answer it has passed,
/// so an owner that stopped answering cannot hold a call, or its prompt, for longer, and it is not sent
/// again after any of these.
/// </para>
/// </remarks>
/// <param name="pipeName">The owner's endpoint, or null when no vault was named.</param>
/// <param name="vaultPath">The vault this bridge was configured with, or empty.</param>
internal sealed class ApproverConnection(string? pipeName, string vaultPath) : IAsyncDisposable
{
    /// <summary>
    /// How long to wait for the approver to answer the door.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Short on purpose. When no approver is running this wait is pure latency in front of a
    /// refusal, and it happens on every call until somebody starts one — which is the ordinary
    /// state of a bridge an MCP client spawned at its own convenience.
    /// </para>
    /// <para>
    /// <b>Half a second is a measurement, not a guess.</b> A whole round trip
    /// against a running approver — process start, connect, prompt, release — measured 248 ms, and
    /// almost none of that is the connect, because <c>ApproverListener</c> always has an instance up
    /// for each lane, so the operating system completes the connect with no application involvement.
    /// With nothing listening, the whole ceiling is added to every refusal.
    /// </para>
    /// </remarks>
    internal static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);

    // Each waits ConnectTimeout for an app that listens nowhere; one that turns the bridge away does so at once.
    private const int _outOfReachRetries = 3;

    /// <summary>How many exchanges this bridge carries at once: as many as may wait for the person, and a few beside them for repeats, a listing and a search.</summary>
    internal const int Lanes = WaitingRequests.MaximumInLine + 4;

    // The app serves 64 connections, so a bridge that is idle again holds only these.
    private const int _idleLanes = 4;

    private static readonly TimeSpan _announceBound = TimeSpan.FromSeconds(5);

    private readonly string _bridge = Guid.NewGuid().ToString("N");
    private readonly object _lanesLock = new();
    private readonly List<Lane> _lanes = [];
    private bool _disposed;

    /// <summary>Who this bridge's client says it is, sent on every attach so the owner can count it; null sends nothing.</summary>
    /// <remarks>Display only (THREATS.md T-3): read when attaching, because the handshake that names the client comes after this connection is built.</remarks>
    internal Func<AttachClient?>? Identity { private get; init; }

    /// <summary>Who holds the other end of the bridge's input on Windows or Linux, read at each attach since another program can take it over.</summary>
    internal Func<InputPeer?>? Asker { private get; init; }

    /// <summary>Who this bridge's client says it is now, or null when it says nothing.</summary>
    internal AttachClient? Client => Identity?.Invoke();

    /// <summary>The globs this bridge answers with, sent on every attach so the owner can say what its agents can see; null sends nothing.</summary>
    /// <remarks>Display only (THREATS.md T-3): every request still carries its own exposure, which is what is enforced.</remarks>
    internal IReadOnlyList<string>? Exposure { private get; init; }

    /// <summary>Cancelled once the client has closed the bridge's standard input, which withdraws every exchange still in flight.</summary>
    internal CancellationToken InputEnded { private get; init; }

    /// <summary>Whether the client has closed the bridge's standard input, so a call made now is never sent and is recorded as cancelled.</summary>
    internal bool HasInputEnded => InputEnded.IsCancellationRequested;

    /// <summary>
    /// The longest an exchange one prompt answers may take: the longest window a person can be given
    /// to answer, and time for the answer to get home, as the CLI waits for its owner.
    /// </summary>
    internal TimeSpan AnswerBound { get; init; } = TimeSpan.FromSeconds(ApprovalLimits.MaximumWindowSeconds + 15);

    /// <summary>
    /// The longest a credential request or a run may take until the owner says its place in the waiting line: the windows of
    /// a few cards ahead of it and its own, and the same margin. Each place the owner reports then sets the
    /// wait to the windows ahead of it and its own (<see cref="LineWaits.For"/>), so a request far back in the line is not cut
    /// off while it waits its turn.
    /// </summary>
    internal TimeSpan ReleaseBound { get; init; } = TimeSpan.FromSeconds((ApprovalLimits.MaximumWindowSeconds * 4) + 15);

    /// <summary>
    /// The longest a withdrawn call waits for the locked app to say what became of its request. A call that ends without knowing is
    /// refused, and the app may still write its own line for it (THREATS.md T-6).
    /// </summary>
    internal TimeSpan WithdrawalBound { get; init; } = LockedAppEndpoint.WithdrawalBound;

    /// <summary>The clock <see cref="AnswerBound"/> and <see cref="ReleaseBound"/> are kept on.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Where the desktop app listens while it is open and locked on the vault, so a request finding no owner waits for its unlock; null waits for none.</summary>
    internal string? LockedAppName { get; set; }

    /// <summary>Tries the owner's pipe once, as <see cref="VaultConnection.ConnectAsync"/> does, whose time runs on the system's clock.</summary>
    internal Func<string, string?, string, TimeSpan, CancellationToken, ValueTask<(ApproverClient? Client, bool OutOfReach)>> Connect { private get; init; } = VaultConnection.ConnectAsync;

    /// <summary>keypaste's home, whose claims tell an app that has the vault and can't be reached from no app; null looks at none.</summary>
    internal string? Home { private get; init; }

    /// <summary>Starts the app installed with this bridge when keypaste is closed, so a request waits on its unlock; null starts nothing.</summary>
    internal ClosedApp? ClosedApp { get; set; }

    /// <summary>Asks the owner to release the secrets an agent's run would inject.</summary>
    /// <param name="request">The run. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call, which withdraws a request already sent; the owner's reply to it, saying whether it was recorded, is still returned.</param>
    /// <returns>The owner's answer, and what became of the exchange.</returns>
    /// <remarks>
    /// Never sent twice. A run whose reply was lost may already have been approved, or released, and
    /// sending it again on a fresh connection would put a second prompt in front of a person who
    /// already answered; it is reported as a failed exchange instead.
    /// </remarks>
    internal ValueTask<Exchange<RunReply>> RunAsync(RunRequest request, CancellationToken cancellationToken) =>
        ExchangeAsync(
            (client, session, token) => client.ReleaseRunAsync(request with { Vault = vaultPath, Session = session }, token),
            ReleaseBound,
            cancellationToken,
            retry: false,
            asked: "run " + string.Join(' ', request.Command),
            gives: reply => reply.HandOver,
            asksAgain: attached => attached.HandsOverAll);

    /// <summary>Asks the owner to decide one credential request.</summary>
    /// <param name="request">What the agent asked for. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call, which withdraws a request already sent; the owner's reply to it, saying whether it was recorded, is still returned.</param>
    /// <returns>The owner's answer, and what became of the exchange.</returns>
    /// <remarks>Never sent twice, as a run is not: a request whose reply was lost may already have been answered by a person.</remarks>
    internal ValueTask<Exchange<CredentialReply>> RequestAsync(
        CredentialRequest request,
        CancellationToken cancellationToken) =>
        ExchangeAsync(
            (client, session, token) => client.RequestAsync(request with { Vault = vaultPath, Session = session }, token),
            ReleaseBound,
            cancellationToken,
            retry: false,
            asked: "a value",
            gives: reply => reply.HandOver);

    /// <summary>Asks the owner to decide an agent's linked set.</summary>
    /// <param name="request">What the agent asked for. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call, which withdraws a request already sent; the owner's reply to it, saying whether it was recorded, is still returned.</param>
    /// <returns>The owner's answer, and what became of the exchange.</returns>
    /// <remarks>Never sent twice: a request whose reply was lost may already have been answered by a person.</remarks>
    internal ValueTask<Exchange<SetReply>> RequestSetAsync(SetRequest request, CancellationToken cancellationToken) =>
        ExchangeAsync(
            (client, session, token) => client.RequestSetAsync(request with { Vault = vaultPath, Session = session }, token),
            ReleaseBound,
            cancellationToken,
            retry: false,
            asked: "a set of values",
            gives: reply => reply.HandOver,
            asksAgain: attached => attached.HandsOverAll);

    /// <summary>Asks the owner to put an agent's request to save a value to the person.</summary>
    /// <param name="request">Where the value goes and why. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call, which withdraws a request already sent.</param>
    /// <returns>The owner's answer, and what became of the exchange.</returns>
    /// <remarks>Never sent twice: a request whose reply was lost may already have been answered by a person.</remarks>
    internal ValueTask<Exchange<SaveReply>> SaveAsync(SaveRequest request, CancellationToken cancellationToken) =>
        ExchangeAsync(
            (client, session, token) => client.SaveAsync(request with { Vault = vaultPath, Session = session }, token),
            ReleaseBound,
            cancellationToken,
            retry: false,
            asked: "save a value");

    /// <summary>Asks the owner for a value by what it is for, which the person may type when the vault holds none.</summary>
    /// <param name="request">What it asks for and why. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call, which withdraws a request already sent.</param>
    /// <returns>The owner's answer, and what became of the exchange.</returns>
    /// <remarks>Never sent twice: a request whose reply was lost may already have been answered by a person.</remarks>
    internal ValueTask<Exchange<ValueReply>> RequestValueAsync(ValueRequest request, CancellationToken cancellationToken) =>
        ExchangeAsync(
            (client, session, token) => client.RequestValueAsync(request with { Vault = vaultPath, Session = session }, token),
            ReleaseBound,
            cancellationToken,
            retry: false,
            asked: "a value",
            gives: reply => reply.HandOver);

    /// <summary>Asks the owner to put an agent's request to change an item to the person.</summary>
    /// <param name="request">The item, the change and why. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call, which withdraws a request already sent.</param>
    /// <returns>The owner's answer, and what became of the exchange.</returns>
    /// <remarks>Never sent twice: a request whose reply was lost may already have been answered by a person.</remarks>
    internal ValueTask<Exchange<ItemChangeReply>> ChangeItemAsync(ItemChangeRequest request, CancellationToken cancellationToken) =>
        ExchangeAsync(
            (client, session, token) => client.ChangeItemAsync(request with { Vault = vaultPath, Session = session }, token),
            ReleaseBound,
            cancellationToken,
            retry: false,
            asked: "change an item");

    /// <summary>Asks the owner which entry names may be shown.</summary>
    /// <param name="request">The exposure to apply. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call, which withdraws a request already sent; the owner's reply to it, saying whether it was recorded, is still returned.</param>
    /// <returns>The reply, and what became of the exchange.</returns>
    /// <param name="waits">Whether the listing waits on a locked app's unlock screen, as it does where no other vault can answer.</param>
    internal ValueTask<Exchange<NamesReply>> ListAsync(
        NamesRequest request,
        CancellationToken cancellationToken,
        bool waits = false) =>
        ExchangeAsync(
            (client, session, token) => client.ListAsync(request with { Vault = vaultPath, Session = session }, token),
            AnswerBound,
            cancellationToken,
            asked: waits ? "item names" : null);

    /// <summary>Asks the owner to search the items it may show.</summary>
    /// <param name="request">What to search for and the exposure to apply. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call, which withdraws a request already sent; the owner's reply to it, saying whether it was recorded, is still returned.</param>
    /// <returns>The reply, and what became of the exchange.</returns>
    /// <param name="waits">Whether the search waits on a locked app's unlock screen, as it does where no other vault can answer.</param>
    internal ValueTask<Exchange<FindReply>> FindAsync(
        FindRequest request,
        CancellationToken cancellationToken,
        bool waits = false) =>
        ExchangeAsync(
            (client, session, token) => client.FindAsync(request with { Vault = vaultPath, Session = session }, token),
            AnswerBound,
            cancellationToken,
            asked: waits ? "a search" : null);

    /// <summary>Tells the owner which of the items a search sent are in the answer the agent gets.</summary>
    /// <param name="request">The search and the items' handles. Its vault and session are filled in here.</param>
    /// <param name="cancellationToken">Cancelled when the client gives up on the call.</param>
    /// <returns>The reply, and what became of the exchange.</returns>
    /// <remarks>Never sent twice: the owner hears of a search once, so a lost reply leaves the answer refused.</remarks>
    internal ValueTask<Exchange<ShownReply>> ShownAsync(ShownRequest request, CancellationToken cancellationToken) =>
        ExchangeAsync(
            (client, session, token) => client.ShownAsync(request with { Vault = vaultPath, Session = session }, token),
            AnswerBound,
            cancellationToken,
            retry: false);

    private async ValueTask<Exchange<T>> ExchangeAsync<T>(
        Func<ApproverClient, string, CancellationToken, ValueTask<T?>> exchange,
        TimeSpan bound,
        CancellationToken cancellationToken,
        bool retry = true,
        string? asked = null,
        Func<T, string?>? gives = null,
        Func<AttachReply, bool>? asksAgain = null)
        where T : class
    {
        if (pipeName is null || vaultPath.Length == 0)
        {
            return new(null, ApproverOutcome.NoVault);
        }

        // A lane carries one exchange at a time, since nothing correlates two replies on one pipe. A call made while every
        // lane is busy is refused rather than queued here: the owner's queue is where requests wait, bounded for everyone
        // (THREATS.md T-11), and a queue in front of it would hide that bound.
        if (Take() is not { } lane)
        {
            return new(null, ApproverOutcome.Busy);
        }

        var isHeld = false;

        try
        {
            // The client giving up, its closing standard input and the bound each withdraw the request
            // the same way, and the owner's reply to the withdrawal is still read.
            var called = Clock.GetTimestamp();
            using var bounded = new CancellationTokenSource(bound, Clock);
            using var withdrawing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, InputEnded, bounded.Token);
            LineWaits.Extend(bounded);
            var withdrawn = withdrawing.Token;

            var (client, attached, outcome) = await AttachedAsync(lane, withdrawn).ConfigureAwait(false);

            // Just after a lock the app still has the vault, saving, and may not listen for requests to wait yet.
            for (var tries = 0; tries < _outOfReachRetries && outcome == ApproverOutcome.OutOfReach && !withdrawn.IsCancellationRequested; tries++)
            {
                (client, attached, outcome) = await AttachedAsync(lane, withdrawn).ConfigureAwait(false);
            }

            // Nothing was sent yet, so a request that finds the app locked waits on its unlock screen and then asks as if it had just come.
            if (outcome == ApproverOutcome.Unreachable && asked is not null && LockedAppName is { } locked)
            {
                // A start of the app adds its own wait before the unlock screen's.
                if (ClosedApp is not null)
                {
                    bounded.CancelAfter(bound + ClosedApp.AppearsWithin);
                }

                switch (await HoldAsync(locked, asked, withdrawn).ConfigureAwait(false))
                {
                    case UnlockHoldOutcome.StayedLocked:
                        return new(null, ApproverOutcome.StayedLocked);
                    case UnlockHoldOutcome.Unrecorded:
                        return new(null, ApproverOutcome.Unrecorded);
                    case UnlockHoldOutcome.Recording:
                        return new(null, ApproverOutcome.Recording);
                    case UnlockHoldOutcome.Refused:
                        return new(null, ApproverOutcome.LockedFull);
                    case UnlockHoldOutcome.OutOfReach:
                        return new(null, ApproverOutcome.OutOfReach);
                    case UnlockHoldOutcome.StartFailed:
                        return new(null, ApproverOutcome.NotStarted);
                    case UnlockHoldOutcome.Unlocked:
                        bounded.CancelAfter(bound);
                        (client, attached, outcome) = await AttachedAfterUnlockAsync(lane, called, withdrawn).ConfigureAwait(false);
                        break;
                }
            }

            if (client is null || attached is not { Attached: true, Session: { } session })
            {
                return new(null, outcome, attached);
            }

            // Before anybody is asked: an owner that can't say whether a value may still be given is asked for none.
            if (gives is not null && !(asksAgain?.Invoke(attached) ?? attached.HandsOver))
            {
                return new(null, ApproverOutcome.Refused, AttachReply.Refused(AuditMethod.Failed, OlderSides.App) with { Older = OlderSide.App });
            }

            var reply = await exchange(client, session, withdrawn).ConfigureAwait(false);

            if (reply is not null && gives?.Invoke(reply) is { } release)
            {
                isHeld = true;
                return new(reply, ApproverOutcome.Answered)
                {
                    HandOver = new HandOver(
                        async token =>
                        {
                            using var ending = CancellationTokenSource.CreateLinkedTokenSource(token, InputEnded);
                            return await client.HandOverAsync(new HandOverRequest(release) { Vault = vaultPath, Session = session }, ending.Token).ConfigureAwait(false);
                        },
                        async stands =>
                        {
                            if (!stands)
                            {
                                await lane.DropAsync().ConfigureAwait(false);
                            }

                            await FreeAsync(lane).ConfigureAwait(false);
                        }),
                };
            }

            if (reply is not null)
            {
                return new(reply, ApproverOutcome.Answered);
            }

            // A request that was withdrawn is not an owner that died, and the difference decides whether to
            // send it again. The connection is finished either way, but re-sending would put a request
            // nobody is waiting for in front of a person, on a fresh connection whose id scopes a different
            // cooldown; and one that can ask a person may already have been answered.
            if (withdrawn.IsCancellationRequested || !retry)
            {
                await lane.DropAsync().ConfigureAwait(false);

                return new(null, ApproverOutcome.Failed);
            }

            // One reconnect, and one retry under the session the request was first sent in. If the
            // owner has locked or restarted since, it refuses rather than answering from a later unlock.
            await lane.DropAsync().ConfigureAwait(false);

            var (reconnected, _, again) = await AttachedAsync(lane, withdrawn).ConfigureAwait(false);

            if (reconnected is null)
            {
                return new(null, again == ApproverOutcome.OutOfReach ? again : ApproverOutcome.Unreachable);
            }

            var retried = await exchange(reconnected, session, withdrawn).ConfigureAwait(false);

            return new(retried, retried is not null ? ApproverOutcome.Answered : ApproverOutcome.Failed);
        }
        finally
        {
            if (!isHeld)
            {
                await FreeAsync(lane).ConfigureAwait(false);
            }
        }
    }

    private async ValueTask FreeAsync(Lane lane)
    {
        bool isOneTooMany;

        lock (_lanesLock)
        {
            isOneTooMany = _lanes.Count > _idleLanes && !_disposed;
            lane.Busy = false;

            if (isOneTooMany)
            {
                _lanes.Remove(lane);
            }
        }

        if (isOneTooMany)
        {
            await lane.DropAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Attaches without asking for anything, so the app shows this AI tool has keypaste loaded before its agent's first request.</summary>
    /// <remarks>It starts nothing, waits for no unlock and records nothing; with a request under way the app already knows.</remarks>
    internal async Task AnnounceAsync(CancellationToken cancellationToken)
    {
        Lane lane;

        lock (_lanesLock)
        {
            if (_disposed || pipeName is null || _lanes.Exists(open => open.Busy))
            {
                return;
            }

            if (_lanes.Count == 0)
            {
                _lanes.Add(new Lane());
            }

            lane = _lanes[0];
            lane.Busy = lane.Announcing = true;
        }

        try
        {
            using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, InputEnded);
            bounded.CancelAfter(_announceBound);
            await AttachedAsync(lane, bounded.Token).ConfigureAwait(false);
        }
        finally
        {
            lock (_lanesLock)
            {
                lane.Busy = lane.Announcing = false;
            }
        }
    }

    /// <summary>Waits on the locked app's unlock screen and preserves its answer about a withdrawn call.</summary>
    private async Task<UnlockHoldOutcome> HoldAsync(string locked, string asked, CancellationToken withdrawn)
    {
        var said = Client;
        var requester = said?.Label ?? said?.Name ?? "an agent";

        try
        {
            var (outcome, refusal) = await UnlockHold.WaitForAgentAsync(locked, requester, asked, Clock, ClosedApp is null ? null : new ClosedAppStart(ClosedApp, vaultPath), withdrawn, WithdrawalBound).ConfigureAwait(false);

            // The agent is told keypaste did not open, or that nothing approves; why goes to the bridge's own log, which its client keeps.
            if (refusal.Length > 0 && outcome is UnlockHoldOutcome.StartFailed or UnlockHoldOutcome.NoApp)
            {
                await Console.Error.WriteLineAsync($"keypaste mcp: {refusal}", CancellationToken.None).ConfigureAwait(false);
            }

            return outcome;
        }
        catch (OperationCanceledException)
        {
            return UnlockHoldOutcome.NoApp;
        }
    }

    /// <summary>Attaches to the owner an unlock just started, which may take a moment to listen.</summary>
    private async ValueTask<(ApproverClient? Client, AttachReply? Attached, ApproverOutcome Outcome)> AttachedAfterUnlockAsync(Lane lane, long called, CancellationToken cancellationToken)
    {
        (ApproverClient? Client, AttachReply? Attached, ApproverOutcome Outcome) attached = (null, null, ApproverOutcome.Unreachable);

        for (var attempt = 0; attempt < 4 && attached.Outcome is ApproverOutcome.Unreachable or ApproverOutcome.OutOfReach && !cancellationToken.IsCancellationRequested; attempt++)
        {
            attached = await AttachedAsync(lane, cancellationToken, Clock.GetElapsedTime(called)).ConfigureAwait(false);
        }

        return attached;
    }

    /// <summary>A lane free now, opened when every one open is busy and fewer than <see cref="Lanes"/> are; null otherwise.</summary>
    private Lane? Take()
    {
        lock (_lanesLock)
        {
            if (_disposed)
            {
                return null;
            }

            if (_lanes.FirstOrDefault(lane => !lane.Busy) is { } free)
            {
                free.Busy = true;
                return free;
            }

            // A lane saying the bridge is there is free in a moment, and never costs an agent a request.
            if (_lanes.Count(lane => !lane.Announcing) >= Lanes)
            {
                return null;
            }

            var opened = new Lane { Busy = true };
            _lanes.Add(opened);
            return opened;
        }
    }

    /// <summary>Connects the lane if need be and attaches, reconnecting once if an idle connection has died.</summary>
    private async ValueTask<(ApproverClient? Client, AttachReply? Attached, ApproverOutcome Outcome)> AttachedAsync(
        Lane lane,
        CancellationToken cancellationToken,
        TimeSpan waited = default)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (client, outOfReach) = await ConnectedAsync(lane, cancellationToken).ConfigureAwait(false);

            if (client is null)
            {
                return (null, null, outOfReach ? ApproverOutcome.OutOfReach : ApproverOutcome.Unreachable);
            }

            var request = new AttachRequest(vaultPath)
            {
                Client = Client,
                Exposure = Exposure,
                Bridge = _bridge,
                Asker = OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ? Asker?.Invoke() : null,
                Waited = waited,
            };

            var attached = await client.AttachAsync(request, cancellationToken).ConfigureAwait(false);

            if (attached is not null)
            {
                return (client, attached, attached.Attached ? ApproverOutcome.Answered : ApproverOutcome.Refused);
            }

            await lane.DropAsync().ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        // An app that takes the connection twice and answers neither is most likely one from before versions answered each other.
        return (null, cancellationToken.IsCancellationRequested ? null : AttachReply.Refused(AuditMethod.Failed, OlderSides.NoAnswer) with { Older = OlderSide.App }, ApproverOutcome.Failed);
    }

    private async ValueTask<(ApproverClient? Client, bool OutOfReach)> ConnectedAsync(Lane lane, CancellationToken cancellationToken)
    {
        if (_disposed || pipeName is null)
        {
            return (null, false);
        }

        if (lane.Client is { IsConnected: true })
        {
            return (lane.Client, false);
        }

        await lane.DropAsync().ConfigureAwait(false);

        (lane.Client, var outOfReach) = await Connect(pipeName, Home, vaultPath, ConnectTimeout, cancellationToken).ConfigureAwait(false);

        return (lane.Client, outOfReach);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        List<Lane> lanes;

        lock (_lanesLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            lanes = [.. _lanes];
        }

        foreach (var lane in lanes)
        {
            await lane.DropAsync().ConfigureAwait(false);
        }
    }

    /// <summary>One connection to the owner, carrying one exchange at a time; it stays open for the next once its exchange ends.</summary>
    private sealed class Lane
    {
        /// <summary>Whether an exchange holds it. Read and written under the connection's lock.</summary>
        internal bool Busy { get; set; }

        /// <summary>Whether it is busy only saying the bridge is there. Read and written under the connection's lock.</summary>
        internal bool Announcing { get; set; }

        internal ApproverClient? Client { get; set; }

        internal async ValueTask DropAsync()
        {
            var going = Client;
            Client = null;

            if (going is not null)
            {
                await going.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
