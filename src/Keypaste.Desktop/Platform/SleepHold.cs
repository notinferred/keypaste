namespace Keypaste.Desktop.Platform;

/// <summary>What holds the computer awake until keypaste has locked: taken again at each wake, and let go of once for each sleep.</summary>
/// <remarks>
/// A sleep takes the hold it found with it, so work that finishes after a wake lets go of that one, never of the one the wake took.
/// </remarks>
internal sealed class SleepHold : IDisposable
{
    private readonly Lock _gate = new();
    private IDisposable? _hold;
    private bool _disposed;

    /// <summary>Holds the next sleep with <paramref name="hold"/>, letting go of one still held.</summary>
    /// <param name="hold">What the system gave; this disposes it.</param>
    internal void Take(IDisposable hold)
    {
        ArgumentNullException.ThrowIfNull(hold);

        IDisposable? before;

        lock (_gate)
        {
            before = _disposed ? hold : _hold;
            _hold = _disposed ? null : hold;
        }

        before?.Dispose();
    }

    /// <summary>Lets the sleep that has begun go ahead once <paramref name="work"/> is done, as <see cref="BeforeSleep.FinishAsync"/> does.</summary>
    internal Task LetGoAfterAsync(Func<Task>? work, TimeSpan limit, TimeProvider? clock = null)
    {
        IDisposable? held;

        lock (_gate)
        {
            held = _hold;
            _hold = null;
        }

        return BeforeSleep.FinishAsync(work, limit, () => held?.Dispose(), clock);
    }

    public void Dispose()
    {
        IDisposable? held;

        lock (_gate)
        {
            _disposed = true;
            held = _hold;
            _hold = null;
        }

        held?.Dispose();
    }
}
