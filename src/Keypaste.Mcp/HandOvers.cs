using System.Collections.Concurrent;
using Keypaste.Mcp.Tools;
using ModelContextProtocol.Protocol;

namespace Keypaste.Mcp;

/// <summary>The answers that give a value, each kept here until <see cref="HandingTransport"/> writes it.</summary>
/// <remarks>
/// The protocol library queues a tool's result before it is written, so it is given a refusal to queue and never the value. Only a yes
/// from the owner, asked as the write begins, puts the answer in its place; whatever goes wrong, the refusal is what the agent gets.
/// </remarks>
/// <param name="clock">What an answer nobody writes is let go by.</param>
internal sealed class HandOvers(TimeProvider clock)
{
    // The library writes a result at once, and drops one whose call was cancelled without saying so.
    private static readonly TimeSpan _writtenWithin = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<RequestId, Held> _held = new();

    /// <summary>Keeps an answer until its call's result is written.</summary>
    /// <param name="call">The agent's call.</param>
    /// <param name="handOver">The value's hand-over.</param>
    /// <param name="settle">Asks the owner and gives the answer, or the refusal in its place.</param>
    /// <param name="cancelled">Cancelled when the agent gives the call up, which lets the value go.</param>
    /// <returns>What the library is given to queue.</returns>
    internal async ValueTask<CallToolResult> HoldAsync(RequestId call, HandOver handOver, Func<CancellationToken, Task<CallToolResult>> settle, CancellationToken cancelled)
    {
        var held = new Held(handOver, settle, cancelled);

        if (!_held.TryAdd(call, held))
        {
            await handOver.DropAsync().ConfigureAwait(false);
            return ToolResults.Refuse(ToolText.NoSession);
        }

        held.Until = clock.CreateTimer(_ => LetGo(call, held), null, _writtenWithin, Timeout.InfiniteTimeSpan);
        held.Cancelled = cancelled.UnsafeRegister(_ => LetGo(call, held), null);

        return ToolResults.Refuse(ToolText.NoSession);
    }

    /// <summary>The answer to write for a call, asked of the owner now; null for a call that gives no value.</summary>
    internal async ValueTask<CallToolResult?> TakeAsync(RequestId call)
    {
        if (!_held.TryRemove(call, out var held))
        {
            return null;
        }

        held.Dispose();
        return await held.Settle(held.Call).ConfigureAwait(false);
    }

    private void LetGo(RequestId call, Held held)
    {
        if (_held.TryRemove(KeyValuePair.Create(call, held)))
        {
            held.Dispose();
            _ = RefusedAsync(held);
        }
    }

    // Settled with nothing left to ask, which records that the agent wasn't given it.
    private static async Task RefusedAsync(Held held)
    {
        await held.HandOver.DropAsync().ConfigureAwait(false);
        await held.Settle(CancellationToken.None).ConfigureAwait(false);
    }

    private sealed class Held(HandOver handOver, Func<CancellationToken, Task<CallToolResult>> settle, CancellationToken call) : IDisposable
    {
        internal HandOver HandOver { get; } = handOver;

        internal Func<CancellationToken, Task<CallToolResult>> Settle { get; } = settle;

        internal CancellationToken Call { get; } = call;

        internal ITimer? Until { get; set; }

        internal CancellationTokenRegistration Cancelled { get; set; }

        public void Dispose()
        {
            Until?.Dispose();
            Cancelled.Unregister();
        }
    }
}
