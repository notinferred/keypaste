using System.Buffers;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// A locked vault's listener can disappear on a change of vault, unlock or quit. One current-user pipe follows
/// the app's pending agent waits through that change, accepting only status and withdrawal for an admitted token.
/// </summary>
internal sealed class AgentWaitReceipts(WaitingToUnlock waiting, TimeProvider clock)
{
    // Reserved from approver names and within a launch endpoint's limit on macOS.
    private const string _prefix = ApproverEndpoint.LockedAppPrefix + "r-";
    private static readonly SearchValues<char> _hex = SearchValues.Create("0123456789abcdef");
    private static readonly TimeSpan _lineBound = TimeSpan.FromSeconds(1);

    /// <summary>How long a quit waits for owed lines and for their results to be collected.</summary>
    internal static readonly TimeSpan CloseGrace = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan _lifetime = WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld;
    // Space for a full list ending every poll throughout the time results are kept.
    internal static readonly int MostPending = WaitingRequests.MaximumInLine * (int)(WaitingToUnlock.UnlockedHeld / UnlockHold.Poll);
    private readonly Lock _gate = new();
    private readonly List<Watch> _pending = [];
    private readonly Queue<(string Token, string VaultKey, bool Recorded, long? WithoutReceipt)> _history = [];
    private TaskCompletionSource? _drained;
    private string? _name;
    private bool _closing;

    private sealed record Watch(string Token, string VaultKey, LockedAppEndpoint Source, string Reference, long Started)
    {
        internal long? Finished { get; set; }
        internal bool? Recorded { get; set; }

        /// <summary>The app still owes its line, so the bridge must hear that for as long as it asks, or both would write it.</summary>
        internal bool Owed { get; set; }
    }

    /// <summary>The bridge's reference to withdraw just this wait if the app cannot write its token back.</summary>
    internal static string NewReference() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>The only form of reference the app remembers.</summary>
    internal static bool IsReference(string? reference) =>
        reference is { Length: 32 } && reference.AsSpan().IndexOfAnyExcept(_hex) < 0;

    /// <summary>A reference works only briefly and on the very listener that admitted the wait.</summary>
    internal string? TokenFor(LockedAppEndpoint source, string reference)
    {
        lock (_gate)
        {
            return _pending.FirstOrDefault(item => ReferenceEquals(item.Source, source)
                && clock.GetElapsedTime(item.Started) < WaitingToUnlock.UnlockedHeld
                && WaitingToUnlock.FixedEquals(item.Reference, reference))?.Token;
        }
    }

    /// <summary>A peer can name only an app receipt pipe, never an arbitrary pipe or path.</summary>
    internal static bool IsName(string? name) =>
        name is not null && name.Length == _prefix.Length + 14 && name.StartsWith(_prefix, StringComparison.Ordinal)
        && name.AsSpan(_prefix.Length).IndexOfAnyExcept(_hex) < 0;

    /// <summary>Registers a held agent wait until its bridge acknowledges the result or its time runs out.</summary>
    internal string? Follow(UnlockWait held, LockedAppEndpoint source, string reference)
    {
        lock (_gate)
        {
            _pending.RemoveAll(Expired);
            if (_closing || _pending.Count >= MostPending)
            {
                return null;
            }

            _pending.Add(new Watch(held.Token, held.VaultKey, source, reference, clock.GetTimestamp()));
            if (_name is null)
            {
                _name = _prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(7));
                _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = ListenAsync(_name, _drained.Task);
            }

            return _name;
        }
    }

    /// <summary>Keeps a wait's receipt past its lifetime while the app goes on trying to write its line.</summary>
    internal void Owes(UnlockWait request)
    {
        lock (_gate)
        {
            if (_pending.FirstOrDefault(item => WaitingToUnlock.FixedEquals(item.Token, request.Token)) is { } watch)
            {
                watch.Owed = true;
            }
        }
    }

    /// <summary>Keep the promised receipt available through a change of vault and the last results on the original listener.</summary>
    internal void Finished(UnlockWait request, bool? recorded)
    {
        if (request.IsNotice && recorded is null)
        {
            Forget(request.Token);
            return;
        }

        lock (_gate)
        {
            var watch = _pending.FirstOrDefault(item => WaitingToUnlock.FixedEquals(item.Token, request.Token));
            if (watch is not null)
            {
                watch.Finished = clock.GetTimestamp();
                watch.Recorded = recorded;
            }

            if (recorded is { } written)
            {
                if (_history.Count == MostPending)
                {
                    _history.Dequeue();
                }

                _history.Enqueue((request.Token, request.VaultKey, written, watch is null ? clock.GetTimestamp() : null));
            }
        }
    }

    /// <summary>A paused bridge can still confirm an older write after the temporary listener closes.</summary>
    internal bool? Recorded(string token, string vaultKey)
    {
        lock (_gate)
        {
            // Newer traffic cannot evict a result still promised to an active bridge.
            var watch = _pending.FirstOrDefault(item => item.VaultKey == vaultKey && WaitingToUnlock.FixedEquals(item.Token, token));
            if (watch is not null && !Expired(watch))
            {
                return watch.Recorded;
            }

            foreach (var line in _history)
            {
                if (line.VaultKey == vaultKey && WaitingToUnlock.FixedEquals(line.Token, token)
                    && (line.WithoutReceipt is not { } ended || clock.GetElapsedTime(ended) < WaitingToUnlock.UnlockedHeld))
                {
                    return line.Recorded;
                }
            }

            return null;
        }
    }

    private bool Expired(Watch watch) =>
        !watch.Owed && clock.GetElapsedTime(watch.Started) >= _lifetime
        || watch.Finished is { } finished && clock.GetElapsedTime(finished) >= WaitingToUnlock.UnlockedHeld;

    /// <summary>Stops following a result its bridge acknowledged.</summary>
    internal void Forget(string token)
    {
        lock (_gate)
        {
            _pending.RemoveAll(item => WaitingToUnlock.FixedEquals(item.Token, token));
            StopIfEmpty();
        }
    }

    /// <summary>Give outstanding writes and their acknowledgements one shared, bounded shutdown grace.</summary>
    /// <param name="written">Done once no line is owed.</param>
    /// <param name="write">Tries the lines still unwritten on the caller's thread.</param>
    internal void Drain(Task written, Action write)
    {
        string? name;
        Task? drained;
        lock (_gate)
        {
            _closing = true;
            name = _name;
            drained = _drained?.Task;
        }

        Task[] pending = drained is null ? [written] : [written, drained];
        var started = Stopwatch.GetTimestamp();
        TimeSpan left;

        do
        {
            write();
            left = CloseGrace - Stopwatch.GetElapsedTime(started);
            // Rounded up, since a part of a millisecond would not wait at all and the last one would be spent trying without a pause.
            if (Task.WaitAll(pending, (int)Math.Ceiling(Math.Clamp(left.TotalMilliseconds, 0, WaitingToUnlock.WriteAgain.TotalMilliseconds))))
            {
                return;
            }
        }
        while (left > TimeSpan.Zero);

        if (name is not null)
        {
            Stop(name);
        }
    }

    private async Task ListenAsync(string name, Task drained)
    {
        using var listener = new KnockListener(name, AnswerAsync, _ => Stop(name));
        using var tick = new PeriodicTimer(WaitingToUnlock.UnlockedHeld, clock);
        while (await Task.WhenAny(drained, tick.WaitForNextTickAsync().AsTask()).ConfigureAwait(false) != drained)
        {
            lock (_gate)
            {
                if (_name != name)
                {
                    return;
                }

                _pending.RemoveAll(Expired);
                StopIfEmpty();
            }
        }
    }

    private void Stop(string name)
    {
        lock (_gate)
        {
            if (_name == name)
            {
                _pending.Clear();
                StopIfEmpty();
            }
        }
    }

    private void StopIfEmpty()
    {
        if (_pending.Count == 0)
        {
            _name = null;
            _drained?.TrySetResult();
            _drained = null;
        }
    }

    private Task AnswerAsync(NamedPipeServerStream pipe, CancellationToken stop)
    {
        string? finished = null;

        JsonObject Answer(JsonObject line)
        {
            var kind = EndpointLines.Text(line, "kind");
            var from = EndpointLines.Text(line, "endpoint");
            Watch? watch = null;
            if (kind is "wait-state" or "cancel-wait" && EndpointLines.Text(line, "token") is { } token)
            {
                lock (_gate)
                {
                    watch = _pending.FirstOrDefault(item => item.Source.Name == from && WaitingToUnlock.FixedEquals(item.Token, token));
                }
            }

            if (watch is null)
            {
                return new JsonObject { ["refusal"] = "keypaste did not hold the request" };
            }

            // An ordinary poll can take back a wait for a closed vault. A withdrawal still reaches the app.
            if (kind == "wait-state" && watch.Source.Stopped)
            {
                waiting.CancelAgent(watch.Token, watch.VaultKey, released: true);
            }

            var reply = LockedAppEndpoint.Status(waiting, watch.Token, watch.VaultKey, kind == "cancel-wait" ? line : null);
            if (EndpointLines.Text(reply, "state") != nameof(UnlockWaitState.Waiting))
            {
                finished = watch.Token;
            }

            return reply;
        }

        return EndpointLines.AnswerAsync(pipe, Answer, _lineBound, TimeProvider.System, stop, acknowledged: _ =>
        {
            if (finished is not null)
            {
                Forget(finished);
            }
        });
    }
}
