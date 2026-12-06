using Keypaste.Core.Browser;

namespace Keypaste.App.Session;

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
    private readonly Lock _gate = new();
    private ITimer? _timer;
    private string? _glanced;
    private bool _disposed;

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

    /// <summary>Raised on the UI thread after each check that found the browsers changed, with what it did.</summary>
    internal event Action<HostCheck>? Checked;

    /// <summary>Checks now and then every <see cref="Every"/>.</summary>
    internal void Start()
    {
        lock (_gate)
        {
            if (!_disposed)
            {
                _timer ??= _clock.CreateTimer(_ => Check(), null, TimeSpan.Zero, Every);
            }
        }
    }

    /// <summary>Checks once, unless nothing the check reads has changed since the last.</summary>
    internal void Check()
    {
        HostCheck check;

        lock (_gate)
        {
            var glanced = _hosts.Glance();

            if (_disposed || string.Equals(glanced, _glanced, StringComparison.Ordinal))
            {
                return;
            }

            check = _hosts.SetUpFound();

            // What the check itself wrote, a manifest or browser-hosts.toml, is no change to check again.
            _glanced = _hosts.Glance();
        }

        _post(() => Checked?.Invoke(check));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
