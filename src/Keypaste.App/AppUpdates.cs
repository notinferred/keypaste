using Keypaste.App.Resources;
using Keypaste.App.Session;
using Keypaste.App.ViewModels;
using Keypaste.Core.Updates;
using Keypaste.Infrastructure;

namespace Keypaste.App;

/// <summary>What the app asks of its updater: Core's <see cref="Updater"/>, or a test's.</summary>
internal interface IAppUpdater : IDisposable
{
    SemanticVersion Running { get; }

    Task<UpdateCheck> CheckAsync(CancellationToken ct);

    Task<UpdateInstall> InstallAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct);

    void ClearStaging();
}

/// <summary>Where the app's updates stand.</summary>
internal enum UpdateState
{
    /// <summary>This copy cannot update itself.</summary>
    Unavailable,

    /// <summary>Nothing checked yet.</summary>
    Unchecked,

    Checking,

    /// <summary>The last check found this version current.</summary>
    Current,

    /// <summary>The last check reached nothing usable.</summary>
    CheckFailed,

    /// <summary>A later release is offered.</summary>
    Available,

    Updating,

    /// <summary>The last update was refused; the release is still offered.</summary>
    Refused,

    /// <summary>Copying a Mac copy from its disk image into Applications.</summary>
    Moving,

    /// <summary>Move to Applications did not copy or check the app; nothing in Applications changed.</summary>
    MoveRefused,
}

/// <summary>
/// The app's updates for one run: a check at launch and every 24 hours while Settings' Check for updates automatically is
/// on, Check now, and the one click that downloads, verifies, installs and relaunches.
/// </summary>
/// <remarks>
/// Nothing installs without <see cref="UpdateCommand"/>, which works with every vault locked: no step reads a vault.
/// Settings › General and the app menu draw this; nothing here opens a window over the person's work.
/// </remarks>
internal sealed partial class AppUpdates : ObservableObject, IDisposable
{
    /// <summary>How long after launch the first check waits, so it never holds up the window.</summary>
    internal static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(10);

    /// <summary>How long one automatic check waits for the next.</summary>
    internal static readonly TimeSpan BetweenChecks = TimeSpan.FromHours(24);

    private readonly IAppUpdater? _updater;
    private readonly DesktopPreferences _preferences;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly CancellationTokenSource _ending = new();
    private ITimer? _timer;
    private bool _checksAutomatically;
    private UpdateState _state;
    private UpdateFeed? _offer;
    private UpdateRefusal? _refusal;
    private UpdateProgress _progress;
    private UpdateInstall? _readiedMove;

    /// <summary>The updates of one run.</summary>
    /// <param name="updater">The running copy's updater, or null where it cannot update itself.</param>
    /// <param name="preferences">The <c>app.toml</c> whose switch turns the automatic checks on and off.</param>
    /// <param name="clock">The clock checks are timed on.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    internal AppUpdates(IAppUpdater? updater, DesktopPreferences preferences, TimeProvider clock, Action<Action> post)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(post);

        _updater = updater;
        _preferences = preferences;
        _clock = clock;
        _post = post;
        _state = updater is null ? UpdateState.Unavailable : UpdateState.Unchecked;
        CheckNowCommand = new AsyncRelayCommand(CheckAsync, () => _updater is not null && _state is not (UpdateState.Checking or UpdateState.Updating));
        UpdateCommand = new AsyncRelayCommand(UpdateAsync, () => IsAvailable);
        MoveToApplicationsCommand = new AsyncRelayCommand(MoveAsync, () => OffersMoveToApplications);
        GetInstallerCommand = new RelayCommand(OpenDownloadPage, () => OffersInstaller);
    }

    /// <summary>Raised when what the menu item says or whether it shows changes.</summary>
    internal event Action? Changed;

    /// <summary>Quits the app once an update is ready, after starting what finishes it; the app's own quit unless a test gives another.</summary>
    internal Action<UpdateInstall>? Relaunch { get; set; }

    internal AsyncRelayCommand CheckNowCommand { get; }

    internal AsyncRelayCommand UpdateCommand { get; }

    internal AsyncRelayCommand MoveToApplicationsCommand { get; }

    internal RelayCommand GetInstallerCommand { get; }

    /// <summary>How this copy was installed, which says who updates a copy that cannot update itself; null where the app composed none.</summary>
    internal InstallRoute? Route { get; init; }

    /// <summary>Opens the download page for a copy unpacked from an archive.</summary>
    internal IWebLauncher? Web { get; init; }

    /// <summary>Readies Move to Applications for a Mac copy on its disk image; null for any other copy.</summary>
    internal Func<UpdateInstall>? MoveToApplications { get; init; }

    internal UpdateState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                OnPropertyChanged(string.Empty);
                CheckNowCommand.NotifyCanExecuteChanged();
                UpdateCommand.NotifyCanExecuteChanged();
                MoveToApplicationsCommand.NotifyCanExecuteChanged();
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Whether the check at launch and every 24 hours is scheduled, as Settings' switch last said.</summary>
    internal bool ChecksAutomatically => _checksAutomatically;

    /// <summary>Whether this copy can update itself, so Settings offers the switch and Check now.</summary>
    internal bool CanUpdateItself => _updater is not null;

    /// <summary>Whether a later release waits for the person's click: Update to … in the menu and Settings.</summary>
    internal bool IsAvailable => _state is UpdateState.Available or UpdateState.Refused;

    internal bool IsUpdating => _state == UpdateState.Updating;

    /// <summary>Whether Check now shows, in place of the update's button.</summary>
    internal bool OffersCheckNow => CanUpdateItself && !IsAvailable && !IsUpdating;

    /// <summary>Whether Settings offers Move to Applications: a Mac copy on its disk image or another disk, not already moving.</summary>
    internal bool OffersMoveToApplications =>
        _updater is null && MoveToApplications is not null && Route?.By is InstalledBy.DiskImage or InstalledBy.OtherVolume && _state is UpdateState.Unavailable or UpdateState.MoveRefused;

    /// <summary>Whether Settings offers the installer: a copy unpacked from an archive on a system that has one.</summary>
    internal bool OffersInstaller => _updater is null && Web is not null && Route?.By == InstalledBy.Archive;

    /// <summary>The command that updates a package manager's copy, which Settings shows to copy; null for any other copy.</summary>
    internal string? PackageUpdateCommand => _updater is null ? Route?.UpdateCommand : null;

    internal bool HasPackageUpdateCommand => PackageUpdateCommand is not null;

    /// <summary>The download's share done, from 0 to 100, while its size is known.</summary>
    internal double Percent => (_progress.Fraction ?? 0) * 100;

    /// <summary>Whether the bar shows how much is done rather than only that something is.</summary>
    internal bool HasPercent => _progress is { Stage: UpdateStage.Downloading, Fraction: not null };

    /// <summary>What the menu item and Settings' button say: Update to 1.0.1.</summary>
    internal string UpdateHeader => UseText.Version(Strings.UpdateToValue, _offer?.Version.ToString() ?? string.Empty);

    /// <summary>The running version, as Settings' row names it.</summary>
    internal string VersionLabel => UseText.Version(Strings.KeypasteVersionValue, _updater?.Running.ToString() ?? Core.CoreInfo.Version);

    /// <summary>The release's line on what changed, while one is offered.</summary>
    internal string? Notes => IsAvailable || IsUpdating ? _offer?.Notes : null;

    internal bool HasNotes => Notes is not null;

    /// <summary>Where updates stand, in a sentence.</summary>
    internal string Status => _state switch
    {
        UpdateState.Unavailable => CannotUpdateItself(Route),
        UpdateState.Moving => Strings.MovingKeypasteToApplications,
        UpdateState.MoveRefused => Strings.KeypasteCouldntMoveItselfToApplications,
        UpdateState.Checking => Strings.CheckingForUpdates,
        UpdateState.Current => Strings.KeypasteIsUpToDate,
        UpdateState.CheckFailed => Strings.UpdateCheckFailed,
        UpdateState.Available => UseText.Version(Strings.KeypasteValueIsAvailable, _offer?.Version.ToString() ?? string.Empty),
        UpdateState.Updating => _progress.Stage switch
        {
            UpdateStage.Downloading => UseText.Version(Strings.DownloadingKeypasteValue, _offer?.Version.ToString() ?? string.Empty),
            UpdateStage.Verifying => UseText.Version(Strings.VerifyingKeypasteValue, _offer?.Version.ToString() ?? string.Empty),
            _ => Strings.RestartingKeypaste,
        },
        UpdateState.Refused => Refused(_refusal),
        _ => Strings.UpdatesNotCheckedYet,
    };

    /// <summary>Starts the automatic checks if Settings' switch is on, and follows the switch from then on.</summary>
    internal void Start()
    {
        if (_updater is null)
        {
            return;
        }

        _updater.ClearStaging();
        _preferences.Changed += OnPreferencesChanged;
        Follow(_preferences.Current.CheckForUpdates, FirstCheck);
    }

    public void Dispose()
    {
        _preferences.Changed -= OnPreferencesChanged;
        _timer?.Dispose();
        _ending.Cancel();
        _ending.Dispose();
        _updater?.Dispose();
    }

    private void OnPreferencesChanged(object? sender, EventArgs e) => Follow(_preferences.Current.CheckForUpdates, TimeSpan.Zero);

    private void Follow(bool on, TimeSpan due)
    {
        if (on == _checksAutomatically)
        {
            return;
        }

        _checksAutomatically = on;
        _timer?.Dispose();
        _timer = on ? _clock.CreateTimer(_ => _post(() => _ = CheckAsync()), null, due, BetweenChecks) : null;
    }

    private async Task CheckAsync()
    {
        if (_updater is null || _state is UpdateState.Checking or UpdateState.Updating)
        {
            return;
        }

        var before = _state;
        State = UpdateState.Checking;
        UpdateCheck check;

        try
        {
            check = await _updater.CheckAsync(_ending.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!check.Answered)
        {
            // A release already offered stays offered when a later check cannot reach the feed.
            State = before is UpdateState.Available or UpdateState.Refused ? before : UpdateState.CheckFailed;
            return;
        }

        _offer = check.Offer;
        _refusal = null;
        State = check.Offer is null ? UpdateState.Current : UpdateState.Available;
    }

    private async Task UpdateAsync()
    {
        if (_updater is null || _offer is not { } offer || !IsAvailable)
        {
            return;
        }

        _progress = new UpdateProgress(UpdateStage.Downloading, 0);
        State = UpdateState.Updating;
        UpdateInstall install;

        try
        {
            install = await _updater.InstallAsync(offer, new Reported(this), _ending.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (install.Refusal is { } refusal)
        {
            _refusal = refusal;
            State = UpdateState.Refused;
            return;
        }

        _progress = new UpdateProgress(UpdateStage.Installing);
        OnPropertyChanged(string.Empty);
        Relaunch?.Invoke(install);
    }

    private void OpenDownloadPage()
    {
#pragma warning disable RS0030 // The download page the person asked to open from Get the installer.
        _ = Web?.OpenAsync(InstallRoute.DownloadPage);
#pragma warning restore RS0030
    }

    private async Task MoveAsync()
    {
        if (MoveToApplications is not { } move || !OffersMoveToApplications)
        {
            return;
        }

        State = UpdateState.Moving;
        UpdateInstall install;

        try
        {
            install = await Task.Run(move).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            State = UpdateState.MoveRefused;
            return;
        }

        if (!install.IsReady)
        {
            State = UpdateState.MoveRefused;
            return;
        }

        _readiedMove = install;
        Relaunch?.Invoke(install);
    }

    /// <summary>Takes back a readied move when the person chose not to quit after all: its copy is removed and Settings offers the move again.</summary>
    internal void StayedOpen()
    {
        if (_state != UpdateState.Moving || _readiedMove is not { } readied)
        {
            return;
        }

        _readiedMove = null;
        readied.Discard();
        State = UpdateState.MoveRefused;
    }

    private static string CannotUpdateItself(InstallRoute? route) => route switch
    {
        { By: InstalledBy.DiskImage } => Strings.ThisCopyRunsFromTheDiskImage,
        { By: InstalledBy.OtherVolume } => Strings.ThisCopyRunsFromAnotherDisk,
        { By: InstalledBy.Archive } => Strings.ThisCopyWasUnpackedFromAnArchive,
        { UpdateCommand: not null } => UseText.InstalledThisCopy(PackageManager(route.By)),
        _ => Strings.ThisCopyCannotUpdateItself,
    };

    // Each package manager's own name, as it writes it.
    private static string PackageManager(InstalledBy by) => by switch
    {
        InstalledBy.Homebrew => "Homebrew",
        InstalledBy.Scoop => "Scoop",
        InstalledBy.Winget => "winget",
        InstalledBy.Apt => "apt",
        _ => "dnf",
    };

    private void Report(UpdateProgress progress) => _post(() =>
    {
        if (_state == UpdateState.Updating)
        {
            _progress = progress;
            OnPropertyChanged(string.Empty);
        }
    });

    private static string Refused(UpdateRefusal? refusal) => refusal switch
    {
        UpdateRefusal.Unreachable => Strings.UpdateRefusedUnreachable,
        UpdateRefusal.ChecksumMismatch => Strings.UpdateRefusedChecksum,
        UpdateRefusal.SignatureInvalid => Strings.UpdateRefusedSignature,
        UpdateRefusal.WrongPublisher => Strings.UpdateRefusedPublisher,
        UpdateRefusal.UnsignedRunningCopy => Strings.UpdateRefusedUnsignedCopy,
        UpdateRefusal.NotNotarized => Strings.UpdateRefusedNotarization,
        UpdateRefusal.NotNewer => Strings.UpdateRefusedNotNewer,
        UpdateRefusal.NoLongerOffered => Strings.UpdateRefusedNoLongerOffered,
        _ => Strings.UpdateRefusedCannotReplace,
    };

    private sealed class Reported(AppUpdates updates) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => updates.Report(value);
    }
}

/// <summary>Core's updater, as the app asks it.</summary>
internal sealed class CoreUpdater(Updater updater) : IAppUpdater
{
    public SemanticVersion Running => updater.Running;

    /// <summary>The running copy's updater, or null where it cannot update itself.</summary>
    internal static CoreUpdater? ForThisProcess(string home) => Updater.ForThisProcess(home) is { } updater ? new CoreUpdater(updater) : null;

    public Task<UpdateCheck> CheckAsync(CancellationToken ct) => updater.CheckAsync(ct);

    public Task<UpdateInstall> InstallAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct) => updater.InstallAsync(offer, progress, ct);

    public void ClearStaging() => updater.ClearStaging();

    public void Dispose() => updater.Dispose();
}
