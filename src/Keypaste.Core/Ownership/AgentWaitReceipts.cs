using System.Buffers;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using Keypaste.Core.Home;

namespace Keypaste.Core.Ownership;

/// <summary>
/// A locked vault's listener can disappear on a change of vault, unlock or quit. One current-user pipe follows
/// the app's pending agent waits through that change, accepting only status and withdrawal for an admitted token.
/// </summary>
internal sealed class AgentWaitReceipts(WaitingToUnlock waiting, TimeProvider clock)
{
    // Reserved from approver names and within a launch endpoint's limit on macOS.
    private const string Prefix = VaultIdentity.LockedAppPrefix + "r-";
    private static readonly SearchValues<char> _hex = SearchValues.Create("0123456789abcdef");
    private static readonly TimeSpan _lineBound = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _lifetime = WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld;
    private readonly Lock _gate = new();
    private readonly List<Watch> _pending = [];
    private TaskCompletionSource? _drained;
    private string? _name;
    private bool _closing;

    private sealed record Watch(string Token, string VaultKey, LockedAppEndpoint Source, string Reference, long Started);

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
        name is not null && name.Length == Prefix.Length + 14 && name.StartsWith(Prefix, StringComparison.Ordinal)
        && name.AsSpan(Prefix.Length).IndexOfAnyExcept(_hex) < 0;

    /// <summary>Registers a held agent wait until its bridge acknowledges the result or its time runs out.</summary>
    internal string? Follow(UnlockWait held, LockedAppEndpoint source, string reference)
    {
        lock (_gate)
        {
            // Room for all held waits and a round still awaiting confirmation. A full pipe leaves the vault's own in use.
            if (_closing || _pending.Count >= WaitingToUnlock.MostWaiting * 2)
            {
                return null;
            }

            _pending.Add(new Watch(held.Token, held.VaultKey, source, reference, clock.GetTimestamp()));
            if (_name is null)
            {
                _name = Prefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(7));
                _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _ = ListenAsync(_name, _drained.Task);
            }

            return _name;
        }
    }

    /// <summary>Stops following a result its bridge acknowledged.</summary>
    internal void Forget(string token)
    {
        lock (_gate)
        {
            _pending.RemoveAll(item => WaitingToUnlock.FixedEquals(item.Token, token));
            StopIfEmpty();
        }
    }

    /// <summary>Allows a bridge to collect a shutdown refusal before the process exits. A silent peer cannot prevent exit.</summary>
    internal void Drain()
    {
        string? name;
        Task? drained;
        lock (_gate)
        {
            _closing = true;
            name = _name;
            drained = _drained?.Task;
        }

        if (name is not null && drained?.Wait(_lineBound) is false)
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

                _pending.RemoveAll(item => clock.GetElapsedTime(item.Started) >= _lifetime);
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

            var stopped = watch.Source.Stopped;
            if (stopped)
            {
                waiting.CancelAgent(watch.Token, watch.VaultKey, released: true);
            }

            var reply = LockedAppEndpoint.Status(waiting, watch.Token, watch.VaultKey, withdraw: !stopped && kind == "cancel-wait");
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
