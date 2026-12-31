using System.IO.Pipes;
using System.Text.Json.Nodes;
using Keypaste.Core.Home;
using Keypaste.Messages.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>
/// The endpoint the desktop app listens on for a vault while it is locked, where an agent's bridge or a terminal that finds no owner
/// asks to wait for the unlock, and then asks how its wait stands.
/// </summary>
/// <remarks>
/// <para>
/// A pipe restricted to the current user, as the approver's is, named from the vault's identity alone, so
/// <c>KEYPASTE_APPROVER</c> and <c>--approver</c> never move it. Each connection carries one line of JSON and gets one back:
/// <c>wait</c>, naming who asks as it names itself (<c>agent</c> or <c>terminal</c>, and its name) and what it asked, answered with
/// a token while <see cref="WaitingToUnlock"/> holds it. A failed write withdraws and records the wait. <c>wait-state</c> asks
/// where a token stands. <c>notice</c> shows a lookup another vault answered. <c>cancel-wait</c> ends an agent's
/// wait or withdraws a notice and says whether the app recorded it. <c>lock</c>, which <c>keypaste lock</c> sends, ends an unlock of the
/// vault under way, its Windows Hello or Touch ID question included, and says whether there was one. A line
/// longer than <see cref="EndpointLines.LongestLine"/>, or none within a second on the app's clock, gets nothing, and anything the
/// app cannot read is refused (docs/security-model.md law 7).
/// </para>
/// <para>
/// A bridge can ask for receipts with a random reference. If the first reply is lost the bridge can withdraw by
/// that reference on this listener alone. Once it has a token it can also use the app's temporary receipt pipe
/// through a change of vault. A bridge confirms a receipt it read with one byte, <c>+</c>.
/// </para>
/// <para>
/// What a same-user process sends here can at most put rows of its own words on the vault's unlock screen and bring keypaste's
/// window forward without the keyboard, or end an unlock under way, which opens nothing; a row asks nothing and wakes no password field,
/// Touch ID or Windows Hello (THREATS.md T-7).
/// Each side refuses a peer running as another user, as on the approver's endpoint (T-10). Another user who takes the name first
/// stops only the waiting: the requester is told what it would be told with no app open.
/// </para>
/// </remarks>
public sealed class LockedAppEndpoint : IDisposable
{
    /// <summary>The longest line either side sends.</summary>
    public const int LongestLine = EndpointLines.LongestLine;

    private static readonly TimeSpan _connectBound = TimeSpan.FromMilliseconds(500);

    // Asked every quarter second by a requester that waits; an app that is up keeps a listener waiting.
    private static readonly TimeSpan _stateConnectBound = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan _lineBound = TimeSpan.FromSeconds(1);

    // The app answers once it has locked, which a busy computer or a save under way holds up.
    private static readonly TimeSpan _lockBound = TimeSpan.FromSeconds(8);

    /// <summary>How long a bridge asks the app what became of a withdrawn request before it answers without knowing.</summary>
    public static readonly TimeSpan WithdrawalBound = TimeSpan.FromSeconds(2);

    private readonly KnockListener _listener;
    private volatile bool _stopped;

    /// <summary>The vault is no longer accepting waits through this endpoint.</summary>
    internal bool Stopped => _stopped;

    private LockedAppEndpoint(string name, VaultIdentity vault, WaitingToUnlock waiting, Action<UnlockWait> added, Action<string> unreachable, TimeProvider clock, Func<bool>? lockNow)
    {
        Name = name;
        _listener = new KnockListener(name, (pipe, stop) => AnswerAsync(pipe, vault, waiting, added, clock, stop, this, lockNow), unreachable);
    }

    /// <summary>The pipe this listens on.</summary>
    public string Name { get; }

    /// <summary>The endpoint a locked app listens on for <paramref name="vault"/>.</summary>
    /// <param name="vault">The vault, as every keypaste process names it.</param>
    /// <returns><see cref="ApproverEndpoint.LockedAppPrefix"/> and the vault's key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vault"/> is null.</exception>
    /// <remarks>As long as the launch endpoint's name, which keeps the socket's path, under the temporary folder, inside macOS's 104 bytes.</remarks>
    public static string NameFor(VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return ApproverEndpoint.LockedAppPrefix + vault.Key;
    }

    /// <summary>Listens on <paramref name="name"/> for requests to <paramref name="vault"/> that wait for its unlock.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="vault">The vault, which each request held here names.</param>
    /// <param name="waiting">The list each request waits in.</param>
    /// <param name="added">Told of each request held once its token reached its requester, on a pool thread.</param>
    /// <param name="unreachable">Told why, when the endpoint cannot be bound and no requester can reach this app.</param>
    /// <param name="clock">The clock a peer's line is bounded on; null for the system's.</param>
    /// <param name="lockNow">Ends an unlock of the vault under way in this app and says whether there was one, on a pool thread; null refuses <c>lock</c>.</param>
    /// <returns>The endpoint, bound before this returns; disposing it stops listening.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException">Another argument is null.</exception>
    public static LockedAppEndpoint Listen(string name, VaultIdentity vault, WaitingToUnlock waiting, Action<UnlockWait> added, Action<string> unreachable, TimeProvider? clock = null, Func<bool>? lockNow = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(waiting);
        ArgumentNullException.ThrowIfNull(added);
        ArgumentNullException.ThrowIfNull(unreachable);

        return new LockedAppEndpoint(name, vault, waiting, added, unreachable, clock ?? TimeProvider.System, lockNow);
    }

    /// <summary>Asks the app listening on <paramref name="name"/> to end an unlock of its vault under way.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <param name="outOfReach">Told when an app is there and this process could not reach it, so an unlock may be under way still.</param>
    /// <returns>
    /// Whether it ended one: false too when no app answered or it doesn't know the request, and null when it took the request and said nothing.
    /// </returns>
    public static async Task<bool?> LockAsync(string name, CancellationToken cancellationToken, Action? outOfReach = null)
    {
        if (!ApproverEndpoint.MayListen(name))
        {
            return false;
        }

        var sent = false;
        var reply = await EndpointLines.ExchangeAsync(name, _connectBound, _lockBound, new JsonObject { ["kind"] = "lock" }, cancellationToken, sent: () => sent = true, outOfReach: outOfReach, orPersonsOwn: true).ConfigureAwait(false);
        return reply is null ? sent ? null : false : reply["locked"] is JsonValue value && value.TryGetValue<bool>(out var locked) && locked;
    }

    /// <summary>Asks the app listening on <paramref name="name"/> to hold a request until the vault's unlock.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="kind">Who asks: <see cref="UnlockWaitKind.Agent"/> or <see cref="UnlockWaitKind.Terminal"/>.</param>
    /// <param name="requester">Who asks, as it names itself.</param>
    /// <param name="asked">A short plain description of what it asked.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <param name="outOfReach">Told when an app is there and this process could not reach it, so nothing was asked.</param>
    /// <param name="connected">Told of the connection before the request is sent; null for none.</param>
    /// <returns>
    /// The token it is held under and empty; null and why not; or null and empty when no app answered, never an exception, as when
    /// nothing listens, the runtime refuses the endpoint, or <paramref name="cancellationToken"/> was cancelled.
    /// </returns>
    public static async Task<(string? Token, string Refusal)> WaitAsync(string name, UnlockWaitKind kind, string requester, string asked, CancellationToken cancellationToken, Action? outOfReach = null, Action<NamedPipeClientStream>? connected = null)
    {
        var (token, refusal, _) = await WaitAsync(name, kind, requester, asked, reference: null, cancellationToken, outOfReach: outOfReach, connected: connected).ConfigureAwait(false);
        return (token, refusal);
    }

    /// <summary>One locked vault's notice of a lookup that another vault answered.</summary>
    public sealed class LookupNotice
    {
        private readonly string _name;
        private readonly string _id;
        private readonly string? _receipts;
        private readonly bool _byReference;

        internal LookupNotice(string name, string id, string? receipts, bool byReference) =>
            (_name, _id, _receipts, _byReference) = (name, id, receipts, byReference);

        /// <summary>Withdraws this notice and asks whether the app recorded the cancellation.</summary>
        /// <param name="bound">How long to ask.</param>
        /// <returns>The app's write result, or null if unknown, and whether the app confirmed a write in progress.</returns>
        public Task<(bool? Recorded, bool Pending)> CancelAsync(TimeSpan bound) => CancelAgentAsync(_name, _id, _receipts, _byReference, bound);
    }

    /// <summary>Shows that the agent asked for names, without waiting for the vault's unlock.</summary>
    /// <param name="name">The locked vault's endpoint.</param>
    /// <param name="requester">The agent's name.</param>
    /// <param name="cancellationToken">Ends delivery if the lookup is cancelled.</param>
    /// <param name="bridge">What tells an agent without a label apart, or null for one the name tells apart.</param>
    /// <returns>The notice to withdraw if the lookup is cancelled, or null if the app held nothing.</returns>
    public static async Task<LookupNotice?> NotifyLookupAsync(string name, string requester, CancellationToken cancellationToken, string? bridge = null)
    {
        var reference = AgentWaitReceipts.NewReference();
        var sent = false;
        var (token, refusal, receipts) = await WaitAsync(name, UnlockWaitKind.Agent, requester, "item names", reference, cancellationToken, () => sent = true, notice: true, bridge: bridge).ConfigureAwait(false);
        if (token is null)
        {
            return sent && refusal.Length == 0 ? new LookupNotice(name, reference, null, byReference: true) : null;
        }

        // This listener handles one connection at a time. The next reply follows delivery of the notice.
        var state = await StateAsync(name, token, cancellationToken).ConfigureAwait(false);
        return state is UnlockWaitState.Gone or UnlockWaitState.Unlocked ? null : new LookupNotice(name, token, receipts, byReference: false);
    }

    internal static async Task<(string? Token, string Refusal, string? Receipts)> WaitAsync(string name, UnlockWaitKind kind, string requester, string asked, string? reference, CancellationToken cancellationToken, Action? sent = null, bool notice = false, Action? outOfReach = null, string? bridge = null, Action<NamedPipeClientStream>? connected = null)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(asked);

        var request = new JsonObject
        {
            ["kind"] = notice ? "notice" : "wait",
            ["from"] = kind == UnlockWaitKind.Terminal ? "terminal" : "agent",
            ["requester"] = Capped(requester, WaitingToUnlock.LongestRequester),
            ["asked"] = Capped(asked, WaitingToUnlock.LongestAsked),
        };

        if (bridge is not null)
        {
            request["bridge"] = bridge;
        }

        if (reference is not null)
        {
            request["receipts"] = true;
            request["reference"] = reference;
        }

        // Nothing listening answers at once, so a computer with no keypaste app open waits for nothing.
        if (!ApproverEndpoint.MayListen(name))
        {
            return (null, string.Empty, null);
        }

        var reply = await EndpointLines.ExchangeAsync(name, _connectBound, _lineBound + _lineBound, request, cancellationToken, finishOnceSent: reference is not null, sent: sent, outOfReach: outOfReach, connected: connected).ConfigureAwait(false);

        if (reply is null)
        {
            return (null, string.Empty, null);
        }

        var receipts = EndpointLines.Text(reply, "receipts");
        return EndpointLines.Text(reply, "token") is { Length: > 0 } token
            ? (token, string.Empty, reference is not null && AgentWaitReceipts.IsName(receipts) ? receipts : null)
            : (null, EndpointLines.Text(reply, "refusal") is { Length: > 0 } refusal ? refusal : "keypaste did not hold the request", null);
    }

    /// <summary>Withdraws a held agent request under its own bound and asks for the outcome of the append.</summary>
    internal static async Task<(bool? Recorded, bool Pending)> CancelAgentAsync(string name, string id, string? receipts, bool byReference = false, TimeSpan? within = null)
    {
        var limit = within ?? WithdrawalBound;
        var request = new JsonObject { ["kind"] = "cancel-wait", [byReference ? "reference" : "token"] = id, ["progress"] = true };
        using var bound = new CancellationTokenSource(limit);
        var unanswered = 0;
        var pending = false;

        // Repeating just the withdrawal recovers a dropped acknowledgement without starting a second wait.
        while (!bound.IsCancellationRequested && (ApproverEndpoint.MayListen(name) || (receipts is not null && ApproverEndpoint.MayListen(receipts))))
        {
            // Two tries fit the limit, so one lost reply is asked for again.
            var reply = await FollowAsync(name, receipts, request, limit / 2, bound.Token).ConfigureAwait(false);
            if (reply?["recorded"] is JsonValue value && value.TryGetValue<bool>(out var recorded))
            {
                return (recorded, false);
            }

            if (!pending)
            {
                if (reply is null && ++unanswered < 2)
                {
                    continue;
                }

                if (reply is null || EndpointLines.Text(reply, "state") != nameof(UnlockWaitState.Waiting))
                {
                    return default;
                }

                // Only this withdrawal reply confirms a write in progress. Later silence cannot take it back.
                pending = true;
                continue;
            }

            try
            {
                await Task.Delay(UnlockHold.Poll, bound.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return (null, pending);
    }

    /// <summary>Asks the locked app on <paramref name="name"/> where a held request stands.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="token">The token it is held under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>Its state, or null when no app answered, as when the vault was unlocked and the app stopped listening, or the check was cut short.</returns>
    public static async Task<UnlockWaitState?> StateAsync(string name, string token, CancellationToken cancellationToken) =>
        (await StateAsync(name, token, null, cancellationToken).ConfigureAwait(false)).State;

    internal static async Task<(UnlockWaitState? State, bool? Recorded)> StateAsync(string name, string token, string? receipts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);

        var request = new JsonObject { ["kind"] = "wait-state", ["token"] = token };
        var reply = await FollowAsync(name, receipts, request, _lineBound + _lineBound, cancellationToken).ConfigureAwait(false);

        return reply is not null && EndpointLines.Text(reply, "state") is { } text && Enum.TryParse<UnlockWaitState>(text, ignoreCase: false, out var state) && Enum.IsDefined(state)
            ? (state, reply["recorded"] is JsonValue value && value.TryGetValue<bool>(out var recorded) ? recorded : null)
            : (null, null);
    }

    private static async Task<JsonObject?> FollowAsync(string name, string? receipts, JsonObject request, TimeSpan bound, CancellationToken cancellationToken)
    {
        if (receipts is null)
        {
            return await EndpointLines.ExchangeAsync(name, _stateConnectBound, bound, request, cancellationToken, acknowledge: request.ContainsKey("reference")).ConfigureAwait(false);
        }

        // A retry on the original listener shares the original exchange's bound.
        using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        either.CancelAfter(_stateConnectBound + bound);
        request["endpoint"] = name;
        var reply = await EndpointLines.ExchangeAsync(receipts, _stateConnectBound, bound, request, either.Token, acknowledge: true).ConfigureAwait(false);
        return reply is null || reply.ContainsKey("refusal")
            ? await EndpointLines.ExchangeAsync(name, _stateConnectBound, bound, request, either.Token).ConfigureAwait(false)
            : reply;
    }

    /// <summary>Stops accepting waits. A bridge can still collect the outcome for a token it holds.</summary>
    public void Dispose()
    {
        _stopped = true;
        _listener.Dispose();
    }

    /// <summary>Answers one connection. A withdrawal can report progress before the app finishes its write.</summary>
    internal static Task AnswerAsync(NamedPipeServerStream pipe, VaultIdentity vault, WaitingToUnlock waiting, Action<UnlockWait> added, TimeProvider clock, CancellationToken stop, LockedAppEndpoint? source = null, Func<bool>? lockNow = null)
    {
        string? recovered = null;
        return EndpointLines.AnswerAsync(pipe, line => Answer(line, vault, waiting, source, token => recovered = token, lockNow),
            _lineBound, clock, stop, reply => Delivered(reply, waiting, added), reply => Undelivered(reply, waiting), reply =>
            {
                if (recovered is not null && reply["recorded"] is not null)
                {
                    waiting.AgentReceipts.Forget(recovered);
                }
            },
            line => EndpointLines.Text(line, "kind") == "lock");
    }

    /// <summary>The reply to one requester's line.</summary>
    internal static JsonObject Answer(JsonObject line, VaultIdentity vault, WaitingToUnlock waiting, LockedAppEndpoint? source = null, Action<string>? recovered = null, Func<bool>? lockNow = null)
    {
        string? Text(string name) => EndpointLines.Text(line, name);

        UnlockWaitKind? From(string? from) => from switch
        {
            "agent" => UnlockWaitKind.Agent,
            "terminal" => UnlockWaitKind.Terminal,
            _ => null,
        };

        switch (Text("kind"))
        {
            case "wait" or "notice" when From(Text("from")) is { } kind && Text("requester") is { } requester && Text("asked") is { } asked:
                var notice = Text("kind") == "notice";
                var reference = Text("reference");
                var listener = kind == UnlockWaitKind.Agent && line["receipts"] is JsonValue value && value.TryGetValue<bool>(out var requested) && requested ? source : null;
                if (notice && (listener is null || asked != "item names"))
                {
                    return new JsonObject { ["refusal"] = "keypaste did not understand the notice" };
                }

                if (listener is not null && (reference is null || !AgentWaitReceipts.IsReference(reference) || waiting.AgentReceipts.TokenFor(listener, reference) is not null))
                {
                    return new JsonObject { ["refusal"] = "keypaste needs a new reference for this request" };
                }

                string? receipts = null;
                bool Reserve(UnlockWait request) => listener is null
                    || reference is not null && (receipts = waiting.AgentReceipts.Follow(request, listener, reference)) is not null;

                var bridge = kind == UnlockWaitKind.Agent && Text("bridge") is { Length: > 0 and <= WaitingToUnlock.LongestRequester } sent ? SessionAuthority.OfBridge(sent) : null;

                if (waiting.TryAdd(kind, requester, vault, asked, null, out var refusal, Reserve, notice, countedAs: bridge) is not { } held)
                {
                    return new JsonObject { ["refusal"] = refusal };
                }

                var reply = new JsonObject { ["token"] = held.Token };
                if (receipts is not null)
                {
                    reply["receipts"] = receipts;
                }

                return reply;
            case "cancel-wait" when Text("token") is { Length: > 0 } cancelled:
                return Status(waiting, cancelled, vault.Key, line);
            case "cancel-wait" when source is not null && Text("reference") is { } lost && waiting.AgentReceipts.TokenFor(source, lost) is { } admitted:
                recovered?.Invoke(admitted);
                return Status(waiting, admitted, vault.Key, line);
            case "wait-state" when Text("token") is { } token:
                return Status(waiting, token, vault.Key);
            case "lock" when lockNow is not null:
                return new JsonObject { ["locked"] = lockNow() };
            default:
                return new JsonObject { ["refusal"] = "keypaste did not understand the request" };
        }
    }

    /// <summary>The same receipt answers a status check and a withdrawal, including one crossing another end.</summary>
    internal static JsonObject Status(WaitingToUnlock waiting, string token, string vaultKey, JsonObject? withdrawal = null)
    {
        if (withdrawal?["progress"] is JsonValue value && value.TryGetValue<bool>(out var progress)
            && progress && waiting.StartCancellation(token, vaultKey))
        {
            return new JsonObject { ["state"] = nameof(UnlockWaitState.Waiting) };
        }

        var state = withdrawal is null ? waiting.StateOf(token, vaultKey) : waiting.CancelAgent(token, vaultKey, released: false);
        return new JsonObject
        {
            ["state"] = state.ToString(),
            ["recorded"] = state == UnlockWaitState.Gone ? waiting.AgentRecord(token, vaultKey) : null,
        };
    }

    // Only a request whose requester holds its token is put in front of the person, so nothing comes forward for one withdrawn.
    private static void Delivered(JsonObject reply, WaitingToUnlock waiting, Action<UnlockWait> added)
    {
        if (EndpointLines.Text(reply, "token") is { } token && waiting.Waiting.FirstOrDefault(request => request.Token == token) is { } held)
        {
            if (held.IsNotice)
            {
                waiting.NoticeDelivered();
                if (!waiting.Waiting.Contains(held))
                {
                    return;
                }
            }

            added(held);
        }
    }

    // A requester whose token could not be written to it was told no app answered, so its request must not wait on the unlock screen.
    private static void Undelivered(JsonObject reply, WaitingToUnlock waiting)
    {
        if (EndpointLines.Text(reply, "token") is { } token)
        {
            // Keep the receipt for a bridge that never saw its token.
            waiting.Withdraw(token);
        }
    }

    private static string Capped(string text, int length) => text.Length <= length ? text : text[..length];
}
