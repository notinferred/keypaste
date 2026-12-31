using System.IO.Pipes;
using System.Text.Json.Nodes;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Messages.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>
/// The endpoint the desktop app listens on for a vault while it is locked, which the browser relay asks to unlock for one
/// request of a paired browser's, and then asks how that unlock stands (THREATS.md T-69).
/// </summary>
/// <remarks>
/// <para>
/// A pipe restricted to the current user, as the locked app's is, named from the vault's identity beside it. Each connection
/// carries one line of JSON and gets one back: <c>browser-unlock</c>, naming the build, the pairing and its key, the tab's URL
/// and the action, answered with a token when <see cref="BrowserUnlocks"/> holds it, which it never does while a vault is unlocked;
/// or <c>browser-unlock-state</c>, naming a token, answered with where it stands and whether every vault in the app is locked. A line longer than <see cref="LongestLine"/>, or none within a second on the app's clock, gets nothing.
/// </para>
/// <para>
/// What a same-user process sends here can at most put a row on keypaste's unlock screen, which wakes it, for a pairing the pairings
/// file lists (T-69, T-50); nothing here releases or writes anything.
/// </para>
/// </remarks>
public sealed class BrowserUnlockEndpoint : IDisposable
{
    /// <summary>The longest line either side sends.</summary>
    public const int LongestLine = EndpointLines.LongestLine;

    private static readonly TimeSpan _connectBound = TimeSpan.FromMilliseconds(200);

    // Asked within a browser's status check, which gives every vault 500 ms in all; an app that is up keeps a listener waiting.
    private static readonly TimeSpan _statusConnectBound = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan _lineBound = TimeSpan.FromSeconds(1);

    private readonly KnockListener _listener;

    private BrowserUnlockEndpoint(string name, VaultIdentity vault, BrowserUnlocks unlocks, Action<BrowserUnlockHeld> held, Action<string> unreachable, TimeProvider clock)
    {
        Name = name;
        _listener = new KnockListener(name, (pipe, stop) => EndpointLines.AnswerAsync(pipe, line => Answer(line, vault, unlocks, held), _lineBound, clock, stop), unreachable);
    }

    /// <summary>The pipe this listens on.</summary>
    public string Name { get; }

    /// <summary>The endpoint a locked app listens on for browsers' unlocks of <paramref name="vault"/>.</summary>
    /// <param name="vault">The vault, as every keypaste process names it.</param>
    /// <returns><see cref="ApproverEndpoint.LockedAppPrefix"/>, <c>u</c> and the vault's key less its first character, as long as the locked app's name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vault"/> is null.</exception>
    public static string NameFor(VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return ApproverEndpoint.LockedAppPrefix + "u" + vault.Key[1..];
    }

    /// <summary>Listens on <paramref name="name"/> for browsers' requests to unlock <paramref name="vault"/>.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="vault">The vault whose unlock a held request waits on.</param>
    /// <param name="unlocks">What holds the one request at a time.</param>
    /// <param name="held">Told of each request held, on a pool thread, to put keypaste's unlock in front of the person.</param>
    /// <param name="unreachable">Told why, when the endpoint cannot be bound.</param>
    /// <param name="clock">The clock a peer's line is bounded on; null for the system's.</param>
    /// <returns>The endpoint, bound before this returns; disposing it stops listening.</returns>
    public static BrowserUnlockEndpoint Listen(string name, VaultIdentity vault, BrowserUnlocks unlocks, Action<BrowserUnlockHeld> held, Action<string> unreachable, TimeProvider? clock = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(unlocks);
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(unreachable);

        return new BrowserUnlockEndpoint(name, vault, unlocks, held, unreachable, clock ?? TimeProvider.System);
    }

    /// <summary>Asks the locked app on <paramref name="name"/> to unlock for one request.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="ask">The request.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <param name="connected">Told of the connection before the request is sent; null for none.</param>
    /// <returns>The token it is held under and empty, or null and why not; null and empty when no app answered.</returns>
    public static async Task<(string? Token, string Refusal)> AskAsync(string name, BrowserUnlockAsk ask, CancellationToken cancellationToken, Action<NamedPipeClientStream>? connected = null)
    {
        ArgumentNullException.ThrowIfNull(ask);

        var reply = await ExchangeAsync(
            name,
            _connectBound,
            new JsonObject
            {
                ["kind"] = "browser-unlock",
                ["browser"] = ask.Browser,
                ["pairing"] = ask.Pairing,
                ["key"] = ask.IdentificationKey,
                ["url"] = ask.Url,
                ["action"] = ask.Action,
            },
            cancellationToken,
            connected).ConfigureAwait(false);

        return reply?["token"] is JsonValue token && token.TryGetValue<string>(out var held) && held.Length > 0
            ? (held, string.Empty)
            : (null, reply?["refusal"] is JsonValue refusal && refusal.TryGetValue<string>(out var why) ? why : string.Empty);
    }

    /// <summary>
    /// Waits until the app on <paramref name="name"/> says a vault was unlocked for a held request. Only that answer counts as one: a check
    /// left unanswered is asked again, and an app that is gone ends the wait.
    /// </summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="token">The token it is held under.</param>
    /// <param name="clock">The clock the checks and the wait's outer bound run on.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>Whether a vault was unlocked for it; false once the app let it go or is gone.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    public static async Task<bool> UnlockedAsync(string name, string token, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(clock);

        // The app's own expiry decides; this bound only keeps the relay from waiting on an app whose clock stopped.
        var deadline = clock.GetUtcNow() + WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld;
        var unanswered = new UnansweredChecks();

        while (clock.GetUtcNow() < deadline)
        {
            await Task.Delay(UnlockHold.Poll, clock, cancellationToken).ConfigureAwait(false);

            switch (await StateAsync(name, token, cancellationToken).ConfigureAwait(false))
            {
                case BrowserUnlockState.Waiting:
                    unanswered.Answered();
                    continue;
                case BrowserUnlockState.Unlocked:
                    return true;
                case BrowserUnlockState.Gone:
                    return false;
                default:
                    if (unanswered.SayGone(name))
                    {
                        return false;
                    }

                    continue;
            }
        }

        return false;
    }

    /// <summary>Asks the locked app on <paramref name="name"/> where a held unlock stands.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="token">The token it is held under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>Its state, or null when no app answered.</returns>
    internal static async Task<BrowserUnlockState?> StateAsync(string name, string token, CancellationToken cancellationToken)
    {
        var reply = await ExchangeAsync(name, _connectBound, new JsonObject { ["kind"] = "browser-unlock-state", ["token"] = token }, cancellationToken).ConfigureAwait(false);

        return reply?["state"] is JsonValue state && state.TryGetValue<string>(out var text) && Enum.TryParse<BrowserUnlockState>(text, ignoreCase: false, out var parsed)
            ? parsed
            : null;
    }

    /// <summary>Asks the app on <paramref name="name"/> whether every vault open in it is locked, asking nobody and holding nothing.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>Whether it is, or null when no app answered.</returns>
    public static async Task<bool?> LockedAsync(string name, CancellationToken cancellationToken)
    {
        var reply = await ExchangeAsync(name, _statusConnectBound, new JsonObject { ["kind"] = "browser-unlock-state", ["token"] = string.Empty }, cancellationToken).ConfigureAwait(false);

        return reply?["locked"] is JsonValue locked && locked.TryGetValue<bool>(out var every) ? every : null;
    }

    /// <summary>Stops listening.</summary>
    public void Dispose() => _listener.Dispose();

    private static JsonObject Answer(JsonObject line, VaultIdentity vault, BrowserUnlocks unlocks, Action<BrowserUnlockHeld> held)
    {
        string? Text(string name) => EndpointLines.Text(line, name);

        switch (Text("kind"))
        {
            case "browser-unlock" when Text("browser") is { } browser && Text("pairing") is { } pairing && Text("key") is { } key && Text("url") is { } url && Text("action") is { } action:
                if (unlocks.TryHold(new BrowserUnlockAsk(browser, pairing, key, url, action), vault, out var refusal) is { } holding)
                {
                    held(holding);
                    return new JsonObject { ["token"] = holding.Token };
                }

                return new JsonObject { ["refusal"] = refusal };
            case "browser-unlock-state" when Text("token") is { } token:
                return new JsonObject { ["state"] = unlocks.StateOf(token).ToString(), ["locked"] = unlocks.EveryVaultLocked };
            default:
                return new JsonObject { ["refusal"] = "keypaste did not understand the request" };
        }
    }

    private static Task<JsonObject?> ExchangeAsync(string name, TimeSpan connectBound, JsonObject request, CancellationToken cancellationToken, Action<NamedPipeClientStream>? connected = null) =>
        EndpointLines.ExchangeAsync(name, connectBound, _lineBound + _lineBound, request, cancellationToken, connected: connected);
}
