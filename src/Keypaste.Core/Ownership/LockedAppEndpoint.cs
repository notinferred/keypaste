using System.IO.Pipes;
using System.Text.Json.Nodes;
using Keypaste.Core.Home;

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
/// where a token stands. <c>cancel-wait</c> ends an agent's wait and says whether the app recorded it. A line
/// longer than <see cref="EndpointLines.LongestLine"/>, or none within a second on the app's clock, gets nothing, and anything the
/// app cannot read is refused (SECURITY.md law 7).
/// </para>
/// <para>
/// What a same-user process sends here can at most put rows of its own words on the vault's unlock screen and bring keypaste's
/// window forward without the keyboard; a row asks nothing and wakes no password field, Touch ID or Windows Hello (THREATS.md T-7).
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

    private readonly KnockListener _listener;

    private LockedAppEndpoint(string name, VaultIdentity vault, WaitingToUnlock waiting, Action<UnlockWait> added, Action<string> unreachable, TimeProvider clock)
    {
        Name = name;
        _listener = new KnockListener(name, (pipe, stop) => AnswerAsync(pipe, vault, waiting, added, clock, stop), unreachable);
    }

    /// <summary>The pipe this listens on.</summary>
    public string Name { get; }

    /// <summary>The endpoint a locked app listens on for <paramref name="vault"/>.</summary>
    /// <param name="vault">The vault, as every keypaste process names it.</param>
    /// <returns><see cref="VaultIdentity.LockedAppPrefix"/> and the vault's key.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vault"/> is null.</exception>
    /// <remarks>As long as the launch endpoint's name, which keeps the socket's path, under the temporary folder, inside macOS's 104 bytes.</remarks>
    public static string NameFor(VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return VaultIdentity.LockedAppPrefix + vault.Key;
    }

    /// <summary>Listens on <paramref name="name"/> for requests to <paramref name="vault"/> that wait for its unlock.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="vault">The vault, which each request held here names.</param>
    /// <param name="waiting">The list each request waits in.</param>
    /// <param name="added">Told of each request held once its token reached its requester, on a pool thread.</param>
    /// <param name="unreachable">Told why, when the endpoint cannot be bound and no requester can reach this app.</param>
    /// <param name="clock">The clock a peer's line is bounded on; null for the system's.</param>
    /// <returns>The endpoint, bound before this returns; disposing it stops listening.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException">Another argument is null.</exception>
    public static LockedAppEndpoint Listen(string name, VaultIdentity vault, WaitingToUnlock waiting, Action<UnlockWait> added, Action<string> unreachable, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(waiting);
        ArgumentNullException.ThrowIfNull(added);
        ArgumentNullException.ThrowIfNull(unreachable);

        return new LockedAppEndpoint(name, vault, waiting, added, unreachable, clock ?? TimeProvider.System);
    }

    /// <summary>Asks the app listening on <paramref name="name"/> to hold a request until the vault's unlock.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="kind">Who asks: <see cref="UnlockWaitKind.Agent"/> or <see cref="UnlockWaitKind.Terminal"/>.</param>
    /// <param name="requester">Who asks, as it names itself.</param>
    /// <param name="asked">A short plain description of what it asked.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>
    /// The token it is held under and empty; null and why not; or null and empty when no app answered, never an exception, as when
    /// nothing listens, the runtime refuses the endpoint, or <paramref name="cancellationToken"/> was cancelled.
    /// </returns>
    public static Task<(string? Token, string Refusal)> WaitAsync(string name, UnlockWaitKind kind, string requester, string asked, CancellationToken cancellationToken) =>
        WaitAsync(name, kind, requester, asked, finishOnceSent: false, cancellationToken);

    internal static async Task<(string? Token, string Refusal)> WaitAsync(string name, UnlockWaitKind kind, string requester, string asked, bool finishOnceSent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(requester);
        ArgumentNullException.ThrowIfNull(asked);

        var request = new JsonObject
        {
            ["kind"] = "wait",
            ["from"] = kind == UnlockWaitKind.Terminal ? "terminal" : "agent",
            ["requester"] = Capped(requester, WaitingToUnlock.LongestRequester),
            ["asked"] = Capped(asked, WaitingToUnlock.LongestAsked),
        };
        // Nothing listening answers at once, so a computer with no keypaste app open waits for nothing.
        if (!Ipc.ApproverEndpoint.MayListen(name))
        {
            return (null, string.Empty);
        }

        var reply = await EndpointLines.ExchangeAsync(name, _connectBound, _lineBound + _lineBound, request, cancellationToken, finishOnceSent).ConfigureAwait(false);

        if (reply is null)
        {
            return (null, string.Empty);
        }

        return EndpointLines.Text(reply, "token") is { Length: > 0 } token
            ? (token, string.Empty)
            : (null, EndpointLines.Text(reply, "refusal") is { Length: > 0 } refusal ? refusal : "keypaste did not hold the request");
    }

    /// <summary>Withdraws a held agent request under its own bound and asks for the outcome of the append.</summary>
    internal static async Task<bool?> CancelAgentAsync(string name, string token)
    {
        var request = new JsonObject { ["kind"] = "cancel-wait", ["token"] = token };
        using var bound = new CancellationTokenSource(_lineBound + _lineBound);
        var unanswered = 0;

        // Repeating just the withdrawal recovers a dropped acknowledgement without starting a second wait.
        while (!bound.IsCancellationRequested && Ipc.ApproverEndpoint.MayListen(name))
        {
            var reply = await EndpointLines.ExchangeAsync(name, _stateConnectBound, _lineBound, request, bound.Token).ConfigureAwait(false);
            if (reply?["recorded"] is JsonValue value && value.TryGetValue<bool>(out var recorded))
            {
                return recorded;
            }

            if (reply is null || !reply.ContainsKey("recorded"))
            {
                if (++unanswered == 2)
                {
                    break;
                }
            }
            else
            {
                // Another end has reserved the row and is still writing its line.
                await Task.Delay(UnlockHold.Poll, CancellationToken.None).ConfigureAwait(false);
            }
        }

        return null;
    }

    /// <summary>Asks the locked app on <paramref name="name"/> where a held request stands.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="token">The token it is held under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>Its state, or null when no app answered, as when the vault was unlocked and the app stopped listening, or the check was cut short.</returns>
    public static async Task<UnlockWaitState?> StateAsync(string name, string token, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(token);

        var reply = await EndpointLines.ExchangeAsync(name, _stateConnectBound, _lineBound + _lineBound, new JsonObject { ["kind"] = "wait-state", ["token"] = token }, cancellationToken).ConfigureAwait(false);

        return reply is not null && EndpointLines.Text(reply, "state") is { } text && Enum.TryParse<UnlockWaitState>(text, ignoreCase: false, out var state) && Enum.IsDefined(state)
            ? state
            : null;
    }

    /// <summary>Stops listening.</summary>
    public void Dispose() => _listener.Dispose();

    /// <summary>Answers one connection and completes any withdrawal before returning.</summary>
    internal static Task AnswerAsync(NamedPipeServerStream pipe, VaultIdentity vault, WaitingToUnlock waiting, Action<UnlockWait> added, TimeProvider clock, CancellationToken stop) =>
        EndpointLines.AnswerAsync(pipe, line => Answer(line, vault, waiting), _lineBound, clock, stop, reply => Delivered(reply, waiting, added), reply => Undelivered(reply, waiting));

    /// <summary>The reply to one requester's line.</summary>
    internal static JsonObject Answer(JsonObject line, VaultIdentity vault, WaitingToUnlock waiting)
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
            case "wait" when From(Text("from")) is { } kind && Text("requester") is { } requester && Text("asked") is { } asked:
                return waiting.TryAdd(kind, requester, vault, asked, out var refusal) is { } held
                    ? new JsonObject { ["token"] = held.Token }
                    : new JsonObject { ["refusal"] = refusal };
            case "cancel-wait" when Text("token") is { Length: > 0 } cancelled:
                return new JsonObject { ["recorded"] = waiting.CancelAgent(cancelled, vault.Key) };
            case "wait-state" when Text("token") is { } token:
                return new JsonObject { ["state"] = waiting.StateOf(token).ToString() };
            default:
                return new JsonObject { ["refusal"] = "keypaste did not understand the request" };
        }
    }

    // Only a request whose requester holds its token is put in front of the person, so nothing comes forward for one withdrawn.
    private static void Delivered(JsonObject reply, WaitingToUnlock waiting, Action<UnlockWait> added)
    {
        if (EndpointLines.Text(reply, "token") is { } token && waiting.Waiting.FirstOrDefault(request => request.Token == token) is { } held)
        {
            added(held);
        }
    }

    // A requester whose token could not be written to it was told no app answered, so its request must not wait on the unlock screen.
    private static void Undelivered(JsonObject reply, WaitingToUnlock waiting)
    {
        if (EndpointLines.Text(reply, "token") is { } token)
        {
            waiting.Withdraw(token);
        }
    }

    private static string Capped(string text, int length) => text.Length <= length ? text : text[..length];
}
