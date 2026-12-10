namespace Keypaste.Core.Tests;

/// <summary>A clock whose every wait ends at once: it moves itself on by the wait, runs the test's step and keeps the wait asked.</summary>
/// <remarks>
/// For code that blocks its own thread until a timer fires, as a save does between attempts, which a <see cref="ManualClock"/> moved from
/// another thread would leave waiting on the test's timing.
/// </remarks>
internal sealed class SteppingClock(DateTimeOffset? start = null) : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<TimeSpan> _waits = [];
    private DateTimeOffset _now = start ?? new DateTimeOffset(2026, 7, 26, 14, 3, 11, TimeSpan.Zero);

    /// <summary>Run as each wait ends, with its number counted from 1, before the code that waited goes on.</summary>
    internal Action<int>? OnWait { get; init; }

    /// <summary>Each wait asked, in order.</summary>
    internal IReadOnlyList<TimeSpan> Waits
    {
        get
        {
            lock (_gate)
            {
                return [.. _waits];
            }
        }
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        int number;

        lock (_gate)
        {
            _waits.Add(dueTime);
            _now += dueTime;
            number = _waits.Count;
        }

        OnWait?.Invoke(number);
        callback(state);
        return new Ended();
    }

    private sealed class Ended : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => false;

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
