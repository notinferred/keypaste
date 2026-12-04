using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Keypaste.Core.Browser;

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
/// or <c>browser-unlock-state</c>, naming a token, answered with where it stands and whether every vault in the app is locked. A line longer than <see cref="LongestLine"/>, or none within a second, gets nothing.
/// </para>
/// <para>
/// What a same-user process sends here can at most put keypaste's unlock in front of the person for a pairing the pairings file
/// lists (T-69, T-50); nothing here releases or writes anything.
/// </para>
/// </remarks>
public sealed class BrowserUnlockEndpoint : IDisposable
{
    /// <summary>The longest line either side sends.</summary>
    public const int LongestLine = 8 * 1024;

    private static readonly TimeSpan _connectBound = TimeSpan.FromMilliseconds(200);

    // A state is asked within a browser's status check, which gives every vault 500 ms in all; an app that is up keeps a listener waiting.
    private static readonly TimeSpan _stateConnectBound = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan _lineBound = TimeSpan.FromSeconds(1);

    private readonly KnockListener _listener;

    private BrowserUnlockEndpoint(string name, BrowserUnlocks unlocks, Action<BrowserUnlockHeld> held, Action<string> unreachable)
    {
        Name = name;
        _listener = new KnockListener(name, (pipe, stop) => AnswerAsync(pipe, unlocks, held, stop), unreachable);
    }

    /// <summary>The pipe this listens on.</summary>
    public string Name { get; }

    /// <summary>The endpoint a locked app listens on for browsers' unlocks of <paramref name="vault"/>.</summary>
    /// <param name="vault">The vault, as every keypaste process names it.</param>
    /// <returns><see cref="LockedAppEndpoint.Prefix"/>, <c>u</c> and the vault's key less its first character, as long as the locked app's name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="vault"/> is null.</exception>
    public static string NameFor(VaultIdentity vault)
    {
        ArgumentNullException.ThrowIfNull(vault);

        return LockedAppEndpoint.Prefix + "u" + vault.Key[1..];
    }

    /// <summary>Listens on <paramref name="name"/> for browsers' requests to unlock.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="unlocks">What holds the one request at a time.</param>
    /// <param name="held">Told of each request held, on a pool thread, to put keypaste's unlock in front of the person.</param>
    /// <param name="unreachable">Told why, when the endpoint cannot be bound.</param>
    /// <returns>The endpoint, bound before this returns; disposing it stops listening.</returns>
    public static BrowserUnlockEndpoint Listen(string name, BrowserUnlocks unlocks, Action<BrowserUnlockHeld> held, Action<string> unreachable)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(unlocks);
        ArgumentNullException.ThrowIfNull(held);
        ArgumentNullException.ThrowIfNull(unreachable);

        return new BrowserUnlockEndpoint(name, unlocks, held, unreachable);
    }

    /// <summary>Asks the locked app on <paramref name="name"/> to unlock for one request.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="ask">The request.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>The token it is held under and empty, or null and why not; null and empty when no app answered.</returns>
    public static async Task<(string? Token, string Refusal)> AskAsync(string name, BrowserUnlockAsk ask, CancellationToken cancellationToken)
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
            cancellationToken).ConfigureAwait(false);

        return reply?["token"] is JsonValue token && token.TryGetValue<string>(out var held) && held.Length > 0
            ? (held, string.Empty)
            : (null, reply?["refusal"] is JsonValue refusal && refusal.TryGetValue<string>(out var why) ? why : string.Empty);
    }

    /// <summary>Asks the locked app on <paramref name="name"/> where a held unlock stands.</summary>
    /// <param name="name">From <see cref="NameFor"/>.</param>
    /// <param name="token">The token it is held under.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <returns>Its state, or null when no app answered, as when a vault was unlocked and the app stopped listening.</returns>
    public static async Task<BrowserUnlockState?> StateAsync(string name, string token, CancellationToken cancellationToken)
    {
        var reply = await ExchangeAsync(name, _stateConnectBound, new JsonObject { ["kind"] = "browser-unlock-state", ["token"] = token }, cancellationToken).ConfigureAwait(false);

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
        var reply = await ExchangeAsync(name, _stateConnectBound, new JsonObject { ["kind"] = "browser-unlock-state", ["token"] = string.Empty }, cancellationToken).ConfigureAwait(false);

        return reply?["locked"] is JsonValue locked && locked.TryGetValue<bool>(out var every) ? every : null;
    }

    /// <summary>Stops listening.</summary>
    public void Dispose() => _listener.Dispose();

    private static async Task AnswerAsync(NamedPipeServerStream pipe, BrowserUnlocks unlocks, Action<BrowserUnlockHeld> held, CancellationToken stop)
    {
        try
        {
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(stop);
            bound.CancelAfter(_lineBound);

            if (await ReadLineAsync(pipe, bound.Token).ConfigureAwait(false) is not { } line)
            {
                return;
            }

            var reply = Answer(line, unlocks, held);
            await WriteLineAsync(pipe, reply, bound.Token).ConfigureAwait(false);

            // Hanging up before the peer has read the reply discards it on Windows, so the peer hangs up first.
            while (await pipe.ReadAsync(new byte[1], bound.Token).ConfigureAwait(false) > 0)
            {
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The peer went, was too slow, or keypaste is stopping: nothing more is owed it.
        }
    }

    private static JsonObject Answer(JsonObject line, BrowserUnlocks unlocks, Action<BrowserUnlockHeld> held)
    {
        string? Text(string name) => line[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

        switch (Text("kind"))
        {
            case "browser-unlock" when Text("browser") is { } browser && Text("pairing") is { } pairing && Text("key") is { } key && Text("url") is { } url && Text("action") is { } action:
                if (unlocks.TryHold(new BrowserUnlockAsk(browser, pairing, key, url, action), out var refusal) is { } holding)
                {
                    held(holding);
                    return new JsonObject { ["token"] = holding.Token };
                }

                return new JsonObject { ["refusal"] = refusal };
            case "browser-unlock-state" when Text("token") is { } token:
                return new JsonObject { ["state"] = unlocks.StateOf(token).ToString(), ["locked"] = unlocks.EveryVaultLocked() };
            default:
                return new JsonObject { ["refusal"] = "keypaste did not understand the request" };
        }
    }

    private static async Task<JsonObject?> ExchangeAsync(string name, TimeSpan connectBound, JsonObject request, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        try
        {
            // Connected off the pool, for the reason ApproverClient.TryConnectAsync gives: a pool-run connect can expire before it tries the pipe.
            await using var pipe = await Ipc.ApproverClient.ConnectPipeAsync(name, connectBound, cancellationToken).ConfigureAwait(false);

            if (pipe is null)
            {
                return null;
            }

            using var bound = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bound.CancelAfter(_lineBound + _lineBound);
            await WriteLineAsync(pipe, request, bound.Token).ConfigureAwait(false);
            return await ReadLineAsync(pipe, bound.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or SocketException or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    private static async Task WriteLineAsync(Stream pipe, JsonObject line, CancellationToken cancellationToken)
    {
        var bytes = Encoding.UTF8.GetBytes(line.ToJsonString() + "\n");

        if (bytes.Length > LongestLine)
        {
            throw new IOException("the line is longer than the endpoint reads");
        }

        await pipe.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await pipe.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One line of JSON, or null when it is too long, not an object or never ends; each side sends one line and nothing after it.</summary>
    /// <remarks>Read as it arrives rather than a byte at a time: on Windows each read is a trip through the thread pool, and a few hundred of them can outlast the line's bound on a busy one.</remarks>
    private static async Task<JsonObject?> ReadLineAsync(Stream pipe, CancellationToken cancellationToken)
    {
        var buffer = new byte[LongestLine];
        var length = 0;

        while (length < buffer.Length)
        {
            var read = await pipe.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);

            if (read == 0)
            {
                return null;
            }

            var end = buffer.AsSpan(length, read).IndexOf((byte)'\n');

            if (end >= 0)
            {
                try
                {
                    return JsonNode.Parse(buffer.AsSpan(0, length + end)) as JsonObject;
                }
                catch (JsonException)
                {
                    return null;
                }
            }

            length += read;
        }

        return null;
    }
}
