using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Keypaste.Core.Ownership;

/// <summary>
/// One line of JSON each way over a locked app's endpoint: the requester writes one and reads one, and hangs up; anything longer
/// than <see cref="LongestLine"/>, not an object, or not ended within the line's bound gets nothing.
/// </summary>
internal static class EndpointLines
{
    /// <summary>The longest line either side sends.</summary>
    internal const int LongestLine = 8 * 1024;

    /// <summary>Reads the requester's line, writes <paramref name="answer"/>'s reply, and waits for the requester to hang up, all within <paramref name="lineBound"/>.</summary>
    /// <param name="pipe">The accepted connection.</param>
    /// <param name="answer">The reply to a line; called on a pool thread.</param>
    /// <param name="lineBound">How long the requester has to send its line and read the reply.</param>
    /// <param name="clock">The clock the bound runs on.</param>
    /// <param name="stop">Stops listening.</param>
    /// <param name="delivered">Told of a reply once it is written; null for none.</param>
    /// <param name="undelivered">Told of a reply that could not be written, as when the requester gave up waiting for it and hung up; null for none.</param>
    /// <param name="acknowledged">Told once a peer confirms it read the reply; null for the usual exchange without confirmation.</param>
    /// <param name="takesItsTime">Whether a line's answer may take longer than <paramref name="lineBound"/>, which then stands still for it; null for none.</param>
    /// <returns>Once the connection is done with; never an exception for a peer that went or was too slow.</returns>
    internal static async Task AnswerAsync(NamedPipeServerStream pipe, Func<JsonObject, JsonObject> answer, TimeSpan lineBound, TimeProvider clock, CancellationToken stop, Action<JsonObject>? delivered = null, Action<JsonObject>? undelivered = null, Action<JsonObject>? acknowledged = null, Func<JsonObject, bool>? takesItsTime = null)
    {
        try
        {
            var connected = clock.GetTimestamp();
            using var bound = new CancellationTokenSource(lineBound, clock);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, bound.Token);

            if (await ReadLineAsync(pipe, either.Token).ConfigureAwait(false) is not { } line)
            {
                return;
            }

            // A lock's own time isn't the requester's. A wait's is: one admitted too late to be told of is withdrawn.
            var isPaused = takesItsTime?.Invoke(line) == true;
            var left = lineBound - clock.GetElapsedTime(connected);

            if (isPaused)
            {
                bound.CancelAfter(Timeout.InfiniteTimeSpan);
            }

            var reply = answer(line);

            if (isPaused)
            {
                bound.CancelAfter(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }

            try
            {
                await WriteLineAsync(pipe, reply, either.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                undelivered?.Invoke(reply);
                return;
            }

            delivered?.Invoke(reply);

            // Hanging up before the peer has read the reply discards it on Windows, so the peer hangs up first.
            var next = new byte[1];
            while (await pipe.ReadAsync(next, either.Token).ConfigureAwait(false) > 0)
            {
                if (next[0] == (byte)'+')
                {
                    acknowledged?.Invoke(reply);
                    acknowledged = null;
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // The peer went, was too slow, or keypaste is stopping: nothing more is owed it.
        }
    }

    /// <summary>Sends one line to the app listening on <paramref name="name"/> and reads its reply.</summary>
    /// <param name="name">The endpoint.</param>
    /// <param name="connectBound">How long the app has to answer the door.</param>
    /// <param name="lineBound">How long the exchange may take once connected.</param>
    /// <param name="request">The line.</param>
    /// <param name="cancellationToken">Cancels the exchange.</param>
    /// <param name="finishOnceSent">Whether to finish a started line within its bound so a cancellation can name the acknowledged wait.</param>
    /// <param name="acknowledge">Whether the app needs confirmation that the bridge read its reply before the app can quit.</param>
    /// <param name="sent">Told when the request was written, even if the reply is lost.</param>
    /// <param name="outOfReach">Told when an app is there and this process could not reach it, so no line was sent.</param>
    /// <param name="orPersonsOwn">As <see cref="Messages.Ipc.ApproverClient.ConnectPipeAsync"/> takes it; only for the lock line.</param>
    /// <param name="connected">Told of the connection once the app has answered the door, before the line is sent.</param>
    /// <returns>The reply, or null when no app answered, the exchange failed, or it was cancelled.</returns>
    internal static async Task<JsonObject?> ExchangeAsync(string name, TimeSpan connectBound, TimeSpan lineBound, JsonObject request, CancellationToken cancellationToken, bool finishOnceSent = false, bool acknowledge = false, Action? sent = null, Action? outOfReach = null, bool orPersonsOwn = false, Action<NamedPipeClientStream>? connected = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);

        try
        {
            // Connected off the pool, for the reason ApproverClient.TryConnectAsync gives: a pool-run connect can expire before it tries the pipe.
            var (reached, unreached) = await Messages.Ipc.ApproverClient.ConnectPipeAsync(name, connectBound, cancellationToken, orPersonsOwn).ConfigureAwait(false);
            await using var pipe = reached;

            if (pipe is null)
            {
                if (unreached)
                {
                    outOfReach?.Invoke();
                }

                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            using var bound = finishOnceSent ? new CancellationTokenSource() : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            bound.CancelAfter(lineBound);
            connected?.Invoke(pipe);
            await WriteLineAsync(pipe, request, bound.Token).ConfigureAwait(false);
            sent?.Invoke();
            var reply = await ReadLineAsync(pipe, bound.Token).ConfigureAwait(false);
            if (acknowledge && reply is not null)
            {
                try
                {
                    await pipe.WriteAsync("+"u8.ToArray(), bound.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException)
                {
                    // A lost acknowledgement cannot undo the reply we read.
                }
            }

            return reply;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or SocketException or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The text a line's member holds, or null when it holds none.</summary>
    internal static string? Text(JsonObject line, string name) =>
        line[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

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
