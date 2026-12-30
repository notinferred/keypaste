using System.ComponentModel;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Desktop.Platform;
using Keypaste.Messages.Ipc;

namespace Keypaste.Desktop.Session;

/// <summary>
/// While a vault open in the app is locked, holds the requests that wait for its unlock, an agent's, a terminal's or a browser's, lists
/// them on its unlock screen as Waiting to unlock (GL-130), and puts them in front of the person through <see cref="BringForward"/>.
/// </summary>
/// <remarks>
/// <para>
/// It listens for every vault the window lists that is locked, and, while every vault is locked, for the vault the unlock screen
/// shows and for the chosen vault, following the unlock screen as its vault changes and the chosen vault as <c>app.toml</c> changes.
/// </para>
/// <para>
/// The first request after a lock is put in front of the person at its vault's unlock; later ones join the list, and a hidden window
/// or closed card comes back for a new one at most once every <see cref="ComesBackAtMost"/>. A browser's row is the person's own click,
/// so <see cref="AskUnlock"/> wakes the unlock at once (THREATS.md T-69); an agent's or a terminal's never does (T-7). No system
/// notification is posted: the row is on the unlock screen, which only the person reads.
/// </para>
/// </remarks>
internal sealed class WaitingList : IDisposable
{
    /// <summary>How often, at most, a hidden window comes back for a new request.</summary>
    internal static readonly TimeSpan ComesBackAtMost = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan _tick = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _choicePoll = TimeSpan.FromSeconds(3);

    private readonly OpenVaults _vaults;
    private readonly WaitingToUnlock _waiting;
    private readonly TimeProvider _clock;
    private readonly Action<string> _unreachable;
    private readonly Func<string, string, FileSystemWatcher> _watch;

    // Read and written on the UI thread only.
    private readonly Dictionary<string, LockedAppEndpoint> _listening = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BrowserUnlockEndpoint> _unlockListening = new(StringComparer.Ordinal);

    // A locked vault's own forms in the list's room, while some vault is unlocked; read and written on the UI thread only.
    private readonly List<IUnlockForm> _forms = [];
    private FileSystemWatcher? _choiceWatcher;
    private ITimer? _choicePoller;
    private ITimer? _ticker;
    private IUnlockForm? _screen;
    private DateTimeOffset? _cameForward;
    private bool _allLocked;
    private bool _disposed;

    /// <summary>Hears nothing until the first unlock screen is given to <see cref="Watch"/>.</summary>
    /// <param name="vaults">The vaults open in the app, whose locked ones it listens for.</param>
    /// <param name="waiting">The list each request waits in.</param>
    /// <param name="clock">The clock rows count down on, and the chosen vault is read again on where <c>app.toml</c> cannot be watched.</param>
    /// <param name="unreachable">Told why, when a vault's endpoint cannot be bound and no requester can reach this app for it.</param>
    /// <param name="watch">Makes the watcher of a directory's file by name, or null for the system's.</param>
    internal WaitingList(OpenVaults vaults, WaitingToUnlock waiting, TimeProvider clock, Action<string> unreachable, Func<string, string, FileSystemWatcher>? watch = null)
    {
        ArgumentNullException.ThrowIfNull(vaults);
        ArgumentNullException.ThrowIfNull(waiting);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(unreachable);

        _vaults = vaults;
        _waiting = waiting;
        _clock = clock;
        _unreachable = unreachable;
        _watch = watch ?? ((directory, file) => new FileSystemWatcher(directory, file));
        _vaults.Opened += OnOpened;
        _vaults.Locked += OnLocked;
        _vaults.PlacesChanged += OnPlacesChanged;
        _waiting.Changed += OnWaitingChanged;
    }

    /// <summary>A paired browser's requests to a locked keypaste (THREATS.md T-69), or null when the app answers none.</summary>
    internal BrowserUnlocks? BrowserUnlocks { private get; init; }

    /// <summary>Whether a request other than a browser's waits for <paramref name="vault"/>, so the unlock it wakes is not the browser's alone.</summary>
    /// <param name="vault">The vault's path.</param>
    /// <returns><see langword="true"/> when another request waits for it.</returns>
    internal bool WaitsBesidesTheUnlock(string vault) =>
        _waiting.Waiting.Any(request => !request.WakesTheUnlock && Core.Settings.ChosenVault.Same(request.Vault, vault));

    /// <summary>Where the request <paramref name="token"/> names stands, or null once forgotten.</summary>
    /// <param name="token">The request's token.</param>
    /// <returns>Its state.</returns>
    internal UnlockWaitState? StateOf(string token) => _waiting.StateOf(token);

    /// <summary>Whether a browser's request, which the person's own click made, waits for <paramref name="vault"/>.</summary>
    /// <param name="vault">The vault's path.</param>
    internal bool WakesTheUnlock(string vault) => _waiting.Waiting.Any(request => request.WakesTheUnlock && ChosenVault.Same(request.Vault, vault));

    /// <summary>The oldest request waiting for a vault <paramref name="which"/> takes, or null.</summary>
    /// <param name="which">Whether a request for the vault at this path can be asked now.</param>
    internal UnlockWait? Next(Func<string, bool> which) => _waiting.Waiting.FirstOrDefault(request => which(request.Vault));

    /// <summary>Lists what the person pressed in their paired browser that needs <paramref name="vault"/> open, so its unlock names the browser.</summary>
    /// <param name="browser">The browser.</param>
    /// <param name="vault">The locked vault's path.</param>
    /// <param name="asked">What it asked, starting with its verb.</param>
    /// <param name="refusal">keypaste's own words for why it isn't held, or empty.</param>
    /// <returns>The request's token, or null where it isn't held, as for a while after the person refused one.</returns>
    internal string? AddFromBrowser(string browser, string vault, string asked, out string refusal)
    {
        refusal = string.Empty;

        if (BrowserUnlocks?.TryAsk(browser, VaultIdentity.Of(Home, vault), asked, out refusal) is not { } token)
        {
            return null;
        }

        _cameForward = _clock.GetUtcNow();
        ShowRows();
        return token;
    }

    /// <summary>Refuses a browser's requests to a locked keypaste the person was asked to unlock for, as their no.</summary>
    internal void RefuseBrowserUnlock() => BrowserUnlocks?.Refused();

    /// <summary>Puts a vault's unlock in front of the person, awake, for a browser's held request, on the UI thread: the vault's path and the request.</summary>
    internal Action<string, BrowserUnlockHeld>? AskUnlock { get; init; }

    /// <summary>Puts a vault's unlock in front of the person for an agent's or a terminal's request, on the UI thread: the vault's path.</summary>
    internal Action<string>? BringForward { get; init; }

    /// <summary>Whether the person has the requests in view already: the unlock card is up, or keypaste's window is the one in use.</summary>
    internal Func<bool> IsShowing { get; init; } = () => true;

    /// <summary>Raised on the UI thread once an agent's or a terminal's request joins the list.</summary>
    internal event EventHandler<UnlockWait>? Joined;

    /// <summary>Raised on the UI thread once the person presses Unlock on a locked vault's asleep form in the list's room.</summary>
    internal event EventHandler<IUnlockForm>? FormWoken;

    /// <summary>Lists the requests waiting for a locked vault on its own form in the list's room too, until the form is disposed; called on the UI thread.</summary>
    /// <param name="form">The vault's unlock form.</param>
    internal void Follow(IUnlockForm form)
    {
        ArgumentNullException.ThrowIfNull(form);

        if (_disposed)
        {
            return;
        }

        _forms.Add(form);
        form.Woken += (_, _) => FormWoken?.Invoke(this, form);
        ShowRows();
    }

    /// <summary>Puts the field of each locked vault's form in the list's room that shows <paramref name="vault"/> to sleep, as the unlock screen's.</summary>
    /// <param name="vault">The vault a request waits for.</param>
    internal void SleepFormsFor(string vault)
    {
        foreach (var form in _forms.Where(form => !form.IsDisposed && form.SelectedPath is { } shown && ChosenVault.Same(shown, vault)))
        {
            form.Sleep();
        }
    }

    /// <summary>Listens for the locked vaults, the vault <paramref name="screen"/> shows and the chosen vault, and follows the screen as its vault changes.</summary>
    /// <param name="screen">The unlock screen just put up; called on the UI thread for each one.</param>
    internal void Watch(IUnlockForm screen)
    {
        ArgumentNullException.ThrowIfNull(screen);

        if (_disposed)
        {
            return;
        }

        if (!ReferenceEquals(_screen, screen))
        {
            if (_screen is not null)
            {
                _screen.PropertyChanged -= OnScreenChanged;
            }

            _screen = screen;
            screen.PropertyChanged += OnScreenChanged;
        }

        Listen();
        ShowRows();
    }

    /// <summary>Stops listening, and lets every request still waiting go, recorded. Doing it twice is not an error.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _vaults.Opened -= OnOpened;
        _vaults.Locked -= OnLocked;
        _vaults.PlacesChanged -= OnPlacesChanged;
        _waiting.Changed -= OnWaitingChanged;

        if (_screen is not null)
        {
            _screen.PropertyChanged -= OnScreenChanged;
            _screen = null;
        }

        StopWatchingChoice();
        _ticker?.Dispose();
        _ticker = null;
        _waiting.Close();

        foreach (var endpoint in _listening.Values)
        {
            endpoint.Dispose();
        }

        _listening.Clear();

        foreach (var endpoint in _unlockListening.Values)
        {
            endpoint.Dispose();
        }

        _unlockListening.Clear();
    }

    // The vault that opened lets its requests go on, and a browser's for any vault.
    private void OnOpened(object? sender, EventArgs e)
    {
        if (sender is AppVaultSession opened && _vaults.PathOf(opened) is { } path)
        {
            _waiting.Unlocked(path);
        }

        // A vault opening ends the round of requests it answered, so a request for another locked vault is put in front of the person again.
        UiThread.Post(() =>
        {
            _cameForward = null;
            Listen();
        });
    }

    // A vault locking ends the last round of requests, so the next one is put in front of the person again.
    private void OnLocked(object? sender, VaultLockReason e) => UiThread.Post(() =>
    {
        _cameForward = null;
        Listen();
    });

    private void OnPlacesChanged(object? sender, EventArgs e) => UiThread.Post(Listen);

    private void OnChoiceChanged(object? sender, FileSystemEventArgs e) => UiThread.Post(Listen);

    private void OnWaitingChanged(object? sender, EventArgs e) => UiThread.Post(ShowRows);

    private void OnChoiceWatchFailed(object? sender, ErrorEventArgs e) => UiThread.Post(() =>
    {
        if (ReferenceEquals(sender, _choiceWatcher))
        {
            PollChoice();
            Listen();
        }
    });

    private void OnScreenChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IUnlockForm.SelectedPath))
        {
            Listen();
        }
    }

    // Nothing is heard before the first unlock screen.
    private void Listen()
    {
        if (_disposed || _screen is null)
        {
            return;
        }

        var allLocked = AllLocked;

        // Every vault locking is the app locking, after which the first request brings the window forward again.
        if (allLocked && !_allLocked)
        {
            _cameForward = null;
        }

        _allLocked = allLocked;

        if (allLocked)
        {
            WatchChoice();
        }
        else
        {
            StopWatchingChoice();
        }

        var wanted = Wanted();

        foreach (var (name, endpoint) in _listening.Where(listening => !wanted.ContainsKey(listening.Key)).ToList())
        {
            // A refresh can see the open vault before OnOpened gets its turn to release the wait.
            var held = _waiting.Waiting.FirstOrDefault(row => row.Kind == UnlockWaitKind.Agent && name == ApproverEndpoint.LockedAppPrefix + row.VaultKey);
            if (held is not null && _vaults.Holding(held.Vault)?.Session.VaultPath is { } opened)
            {
                _waiting.Unlocked(opened);
            }

            endpoint.Dispose();
            _listening.Remove(name);
        }

        foreach (var (name, vault) in wanted.Where(want => !_listening.ContainsKey(want.Key)))
        {
            // Owned by _listening from here, and disposed once no longer wanted or at quit. CA2000 cannot see a lifetime that leaves the method.
#pragma warning disable CA2000
            _listening[name] = LockedAppEndpoint.Listen(name, VaultIdentity.Of(Home, vault), _waiting, held => UiThread.Post(() => Added(held, vault)), _unreachable, _clock, () => _vaults.LockRequested(vault));
#pragma warning restore CA2000
        }

        ListenForBrowsers(wanted);
    }

    // Beside each vault's endpoint, one a paired browser asks to unlock for one request on, while the app answers browsers.
    private void ListenForBrowsers(Dictionary<string, string> wanted)
    {
        // Kept for an unlocked vault too, so the relay asks the app whether the unlock was done for its request before finishing it.
        var unlockWanted = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var vault in BrowserUnlocks is null ? [] : wanted.Values.Concat(_vaults.Listed.Select(open => _vaults.PathOf(open.Session)).OfType<string>()))
        {
            unlockWanted.TryAdd(BrowserUnlockEndpoint.NameFor(VaultIdentity.Of(Home, vault)), vault);
        }

        foreach (var (name, endpoint) in _unlockListening.Where(listening => !unlockWanted.ContainsKey(listening.Key)).ToList())
        {
            endpoint.Dispose();
            _unlockListening.Remove(name);
        }

        foreach (var (name, vault) in unlockWanted.Where(want => !_unlockListening.ContainsKey(want.Key)))
        {
            // Owned by _unlockListening from here, and disposed once no longer wanted or at quit.
#pragma warning disable CA2000
            _unlockListening[name] = BrowserUnlockEndpoint.Listen(name, VaultIdentity.Of(Home, vault), BrowserUnlocks!, held => UiThread.Post(() => AskedByBrowser(vault, held)), _unreachable, _clock);
#pragma warning restore CA2000
        }
    }

    // Keyed by endpoint, so a vault both listed and on the unlock screen or chosen binds its endpoint once.
    private Dictionary<string, string> Wanted()
    {
        var vaults = _vaults.Listed.Where(open => !open.Session.IsUnlocked).Select(open => _vaults.PathOf(open.Session));

        if (AllLocked)
        {
            vaults = vaults.Prepend(ChosenVault.Read(Home)).Prepend(_screen?.SelectedPath);
        }

        var wanted = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var vault in vaults.OfType<string>())
        {
            wanted.TryAdd(LockedAppEndpoint.NameFor(VaultIdentity.Of(Home, vault)), vault);
        }

        return wanted;
    }

    // With no vault unlocked, the window shows the unlock screen last given to Watch.
    private bool AllLocked => _vaults.Unlocked.Count == 0;

    private string Home => _vaults.Home;

    // An agent's or a terminal's request: the first after a lock is put in front of the person, and a hidden one comes back at most every 30 seconds.
    private void Added(UnlockWait request, string vault)
    {
        if (_disposed)
        {
            return;
        }

        ShowRows();
        // The wait can end while its display is still queued on the UI thread.
        if (!_waiting.Waiting.Contains(request))
        {
            return;
        }

        Joined?.Invoke(this, request);
        if (_disposed || !_waiting.Waiting.Contains(request))
        {
            return;
        }

        var now = _clock.GetUtcNow();

        if (_cameForward is null || (!IsShowing() && now - _cameForward >= ComesBackAtMost))
        {
            _cameForward = now;
            BringForward?.Invoke(vault);
        }
    }

    // A browser's request is the person's own click in their paired browser, so its unlock comes forward awake.
    private void AskedByBrowser(string vault, BrowserUnlockHeld held)
    {
        if (_disposed)
        {
            return;
        }

        _cameForward = _clock.GetUtcNow();
        ShowRows();
        AskUnlock?.Invoke(vault, held);
    }

    // Each row counts down on the clock while any request waits.
    private void ShowRows()
    {
        if (_disposed)
        {
            return;
        }

        var waiting = _waiting.Waiting;
        var now = _clock.GetUtcNow();
        _screen?.ShowWaiting(waiting, now);
        _forms.RemoveAll(form => form.IsDisposed);

        foreach (var form in _forms)
        {
            form.ShowWaiting(waiting, now);
        }

        if (waiting.Count > 0)
        {
            _ticker ??= _clock.CreateTimer(_ => UiThread.Post(ShowRows), null, _tick, _tick);
        }
        else
        {
            _ticker?.Dispose();
            _ticker = null;
        }
    }

    // `keypaste use` changes the chosen vault while the app stays locked, with no lock or change of screen to follow.
    private void WatchChoice()
    {
        if (_choiceWatcher is not null || _choicePoller is not null)
        {
            return;
        }

        var settings = KeypasteHome.SettingsPath(Home);

        try
        {
            _choiceWatcher = _watch(Path.GetDirectoryName(settings)!, Path.GetFileName(settings));
            _choiceWatcher.Changed += OnChoiceChanged;
            _choiceWatcher.Created += OnChoiceChanged;
            _choiceWatcher.Deleted += OnChoiceChanged;
            _choiceWatcher.Renamed += OnChoiceChanged;
            _choiceWatcher.Error += OnChoiceWatchFailed;
            _choiceWatcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            PollChoice();
        }
    }

    // Where the system refuses or drops the watch, as at Linux's limit on watches, the choice is read again on the clock until the next unlock.
    private void PollChoice()
    {
        _choiceWatcher?.Dispose();
        _choiceWatcher = null;
        _choicePoller ??= _clock.CreateTimer(_ => UiThread.Post(Listen), null, _choicePoll, _choicePoll);
    }

    private void StopWatchingChoice()
    {
        _choiceWatcher?.Dispose();
        _choiceWatcher = null;
        _choicePoller?.Dispose();
        _choicePoller = null;
    }
}
