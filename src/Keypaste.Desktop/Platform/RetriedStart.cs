namespace Keypaste.Desktop.Platform;

/// <summary>Starts something the system may not be ready for yet, trying again for about a minute.</summary>
internal sealed class RetriedStart : IDisposable
{
    /// <summary>How long after each failure it tries again; after the last it has failed.</summary>
    internal static readonly IReadOnlyList<TimeSpan> Waits =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8), TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30)];

    private readonly Func<bool> _start;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private ITimer? _timer;
    private int _failures;
    private bool _disposed;

    /// <param name="start">Starts it, answering whether it did; tried here first.</param>
    /// <param name="clock">What the waits are measured on.</param>
    /// <param name="post">The hop to the thread this is made and disposed on.</param>
    internal RetriedStart(Func<bool> start, TimeProvider clock, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(post);

        _start = start;
        _clock = clock;
        _post = post;
        Try();
    }

    internal bool Started { get; private set; }

    /// <summary>Whether every try has failed; false while one is still to come.</summary>
    internal bool Failed => !Started && _failures > Waits.Count;

    public void Dispose()
    {
        _disposed = true;
        _timer?.Dispose();
        _timer = null;
    }

    private void Try()
    {
        _timer?.Dispose();
        _timer = null;

        if (_disposed)
        {
            return;
        }

        Started = _start();

        if (!Started && _failures++ < Waits.Count)
        {
            _timer = _clock.CreateTimer(_ => _post(Try), null, Waits[_failures - 1], Timeout.InfiniteTimeSpan);
        }
    }
}
