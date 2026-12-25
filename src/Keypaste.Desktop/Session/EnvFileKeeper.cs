using Keypaste.Core.Projects;

namespace Keypaste.Desktop.Session;

/// <summary>
/// Keeps one open vault's project folders up to date: after each unlock, save and merge, and when a look every few seconds finds a file
/// changed by hand. Its work runs off the window's thread, one pass at a time.
/// </summary>
internal sealed class EnvFileKeeper : IDisposable
{
    /// <summary>How often the files are looked at for a change by hand.</summary>
    internal static readonly TimeSpan Poll = TimeSpan.FromSeconds(5);

    // An item that expires changes no file and no vault, and a write that failed may work now, so every file is judged again this often.
    private const int _pollsPerFullPass = 12;

    private readonly AppVaultSession _session;
    private readonly Lock _gate = new();
    private readonly ITimer _poll;
    private KeptEnvFiles? _files;
    private Task _working = Task.CompletedTask;
    private bool _again;
    private bool _busy;
    private bool _disposed;
    private int _polls;

    internal EnvFileKeeper(AppVaultSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        _session = session;
        _session.Opened += OnOpened;
        _session.Saved += OnSaved;
        _session.Merged += OnMerged;
        _session.Locked += OnLocked;
        _poll = session.Clock.CreateTimer(_ => Queue(looking: true), null, Poll, Poll);
        OnOpened(this, EventArgs.Empty);
    }

    /// <summary>The open vault's kept files, for the screens, or null while it is locked. Its calls read the disk, so a window makes them off its thread.</summary>
    internal KeptEnvFiles? Files
    {
        get
        {
            lock (_gate)
            {
                return _files;
            }
        }
    }

    /// <summary>The pass running or last run.</summary>
    internal Task Working
    {
        get
        {
            lock (_gate)
            {
                return _working;
            }
        }
    }

    /// <summary>Raised off the window's thread after each pass, and at a lock.</summary>
    internal event EventHandler? Changed;

    /// <summary>Asks something of the open vault's kept files off the window's thread, and says that they changed once it is done.</summary>
    /// <param name="ask">What is asked, which may read and write the disk.</param>
    /// <param name="locked">The answer while the vault is locked, or once it locks on the way.</param>
    internal Task<T> AskAsync<T>(Func<KeptEnvFiles, T> ask, T locked) => Task.Run(() =>
    {
        try
        {
            return Files is { } files ? ask(files) : locked;
        }
        catch (ObjectDisposedException)
        {
            return locked;
        }
        finally
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    });

    /// <inheritdoc/>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _files = null;
        }

        _session.Opened -= OnOpened;
        _session.Saved -= OnSaved;
        _session.Merged -= OnMerged;
        _session.Locked -= OnLocked;
        _poll.Dispose();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        var files = _session.EnvFiles();

        lock (_gate)
        {
            _files = _disposed ? null : files;
        }

        Queue(looking: false);
    }

    private void OnSaved(object? sender, EventArgs e) => Queue(looking: false);

    private void OnMerged(object? sender, MergeResult e) => Queue(looking: false);

    private void OnLocked(object? sender, VaultLockReason e)
    {
        lock (_gate)
        {
            _files = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Queue(bool looking)
    {
        lock (_gate)
        {
            if (_disposed || _files is null || (_busy && looking))
            {
                return;
            }

            if (_busy)
            {
                _again = true;
                return;
            }

            _busy = true;
            _working = Task.Run(() => Work(looking && ++_polls % _pollsPerFullPass != 0));
        }
    }

    private void Work(bool onlyIfChanged)
    {
        while (true)
        {
            var files = Files;

            try
            {
                if (files is not null && (!onlyIfChanged || files.LooksChanged()))
                {
                    files.Refresh();
                    Changed?.Invoke(this, EventArgs.Empty);
                }
            }
            catch
            {
                lock (_gate)
                {
                    _busy = _again = false;
                }

                Changed?.Invoke(this, EventArgs.Empty);
                throw;
            }

            lock (_gate)
            {
                if (!_again)
                {
                    _busy = false;
                    return;
                }

                _again = false;
            }

            onlyIfChanged = false;
        }
    }
}
