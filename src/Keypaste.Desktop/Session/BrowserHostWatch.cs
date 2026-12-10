using Keypaste.Core.Browser;

namespace Keypaste.Desktop.Session;

/// <summary>
/// The running app's check of the browsers, at start and every <see cref="Every"/>: it sets up each browser keypaste's extension
/// is installed in and finds each one another program took from keypaste (<see cref="BrowserHosts.SetUpFound"/>).
/// </summary>
/// <remarks>A check whose <see cref="BrowserHosts.Glance"/> is unchanged since the last opens no file.</remarks>
internal sealed class BrowserHostWatch : IDisposable
{
    /// <summary>How long one check waits for the next.</summary>
    internal static readonly TimeSpan Every = TimeSpan.FromSeconds(30);

    private readonly BrowserHosts _hosts;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly Lock _checking = new();
    private ITimer? _timer;
    private string? _glanced;
    private volatile bool _disposed;

    /// <param name="hosts">The browsers' hosts, keeping <c>browser-hosts.toml</c>.</param>
    /// <param name="clock">The clock checks are timed on.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    internal BrowserHostWatch(BrowserHosts hosts, TimeProvider clock, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(hosts);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(post);

        _hosts = hosts;
        _clock = clock;
        _post = post;
    }

    /// <summary>Raised on the UI thread after each check that found the browsers changed, with what it did; never once disposed.</summary>
    internal event Action<HostCheck>? Checked;

    /// <summary>Checks now and then every <see cref="Every"/>.</summary>
    internal void Start()
    {
        if (!_disposed)
        {
            _timer ??= _clock.CreateTimer(_ => Check(), null, TimeSpan.Zero, Every);
        }
    }

    /// <summary>Checks once, unless nothing the check reads has changed since the last.</summary>
    internal void Check()
    {
        HostCheck check;

        lock (_checking)
        {
            var glanced = _hosts.Glance();

            if (_disposed || string.Equals(glanced, _glanced, StringComparison.Ordinal))
            {
                return;
            }

            check = _hosts.SetUpFound();

            // Taken before the check, so a change made while it ran is checked next time, and kept only from a check that
            // gave up on nothing, so the next tick tries again; its own writes cost one more check.
            _glanced = check.Complete ? glanced : null;
        }

        _post(() =>
        {
            if (!_disposed)
            {
                Checked?.Invoke(check);
            }
        });
    }

    /// <summary>Stops the checks without waiting for one under way, whose result then reaches nobody.</summary>
    public void Dispose()
    {
        _disposed = true;
        Interlocked.Exchange(ref _timer, null)?.Dispose();
    }
}
