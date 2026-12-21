using Keypaste.Core.Install;
using Keypaste.Core.Settings;
using Keypaste.Core.Updates;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Infrastructure;

namespace Keypaste.Desktop.ViewModels;

/// <summary>What the app asks of its updater: Core's <see cref="Updater"/>, or a test's.</summary>
internal interface IAppUpdater : IDisposable
{
    SemanticVersion Running { get; }

    Task<UpdateCheck> CheckAsync(CancellationToken ct);

    Task<UpdateInstall> PrepareAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct);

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

    /// <summary>A later release is offered and not downloaded, since Check for updates automatically is off.</summary>
    Available,

    /// <summary>The offered release is downloading and being checked; the installed app is as it was.</summary>
    Preparing,

    /// <summary>The offered release passed every check and waits for Update now or a quit.</summary>
    Ready,

    /// <summary>The last download or check of the release was refused; the release is still offered and the next check tries again.</summary>
    Refused,

    /// <summary>Copying a Mac copy from its disk image into Applications.</summary>
    Moving,

    /// <summary>Move to Applications did not copy or check the app; nothing in Applications changed.</summary>
    MoveRefused,

    /// <summary>Update now was chosen: the app is quitting into the update.</summary>
    Installing,
}

/// <summary>
/// The app's updates for one run: a check at launch and every 24 hours while Settings' Check for updates automatically is
/// on, a download and every check T-67 lists as soon as a check finds a release, and the install, at Update now or at a quit.
/// </summary>
/// <remarks>
/// Nothing installs at a quit unless <see cref="MayInstallAtQuit"/> says so, the one place that decides it; Update now
/// installs at once. No step reads a vault, so it all works with every vault locked. Settings › About, the app menu and the
/// notice at the window's foot draw this; nothing here opens a window over the person's work.
/// </remarks>
internal sealed partial class AppUpdates : ObservableObject, IDisposable
{
    /// <summary>How long after launch the first check waits, so it never holds up the window.</summary>
    internal static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(10);

    /// <summary>How long one automatic check waits for the next.</summary>
    internal static readonly TimeSpan BetweenChecks = TimeSpan.FromHours(24);

    /// <summary>How long after this computer first found a release a quit may install it unasked.</summary>
    internal static readonly TimeSpan InstallAtQuitAfter = TimeSpan.FromHours(48);

    /// <summary>
    /// How recent the last answered check must be for a quit to install: a day's check and an hour to spare, so a release
    /// withdrawn within its 48 hours stops installing on a computer once that computer's next check sees it.
    /// </summary>
    internal static readonly TimeSpan LastCheckFresh = TimeSpan.FromHours(25);

    /// <summary>Where a release's notes are read: the product's CHANGELOG, at the section its version names, as keypaste.com links it.</summary>
    internal const string ChangelogAddress = "https://github.com/notinferred/keypaste/blob/main/CHANGELOG.md";

    private readonly IAppUpdater? _updater;
    private readonly DesktopPreferences _preferences;
    private readonly TimeProvider _clock;
    private readonly Action<Action> _post;
    private readonly CancellationTokenSource _ending = new();
    private ITimer? _timer;
    private bool _checksAutomatically;
    private UpdateState _state;
    private UpdateFeed? _offer;
    private SemanticVersion? _lastCheckOffered;
    private DateTimeOffset _lastCheckAt;
    private string? _message;
    private (SemanticVersion Version, UpdateInstall Install)? _staged;
    private UpdateRefusal? _refusal;
    private UpdateProgress _progress;
    private UpdateInstall? _readiedMove;
    private bool _started;
    private bool _finished;
    private bool _noticeDismissed;
    private bool _justUpdated;
    private string? _updatedNotes;

    /// <summary>The updates of one run.</summary>
    /// <param name="updater">The running copy's updater, or null where it cannot update itself.</param>
    /// <param name="preferences">The <c>app.toml</c> whose switches turn the automatic checks and installs on and off, and which keeps the updater's records.</param>
    /// <param name="clock">The clock checks and the 48 hours are timed on.</param>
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
        CheckNowCommand = new AsyncRelayCommand(CheckAsync, () => _updater is not null && _state is not (UpdateState.Checking or UpdateState.Preparing or UpdateState.Installing));
        UpdateCommand = new AsyncRelayCommand(UpdateAsync, () => OffersUpdateNow);
        MoveToApplicationsCommand = new AsyncRelayCommand(MoveAsync, () => OffersMoveToApplications);
        GetInstallerCommand = new RelayCommand(OpenDownloadPage, () => OffersInstaller);
        OpenUpdateSiteCommand = new RelayCommand(OpenDownloadPage, () => ShowsResult && _state == UpdateState.Refused && Web is not null);
        WhatsNewCommand = new RelayCommand(OpenWhatsNew, () => WhatsNewVersion is not null);
        DisableAutomaticUpdatesCommand = new RelayCommand(() => InstallsAutomatically = false, () => InstallsAutomatically);
        DismissNoticeCommand = new RelayCommand(() =>
        {
            _noticeDismissed = true;
            Refresh();
        });
        _preferences.Changed += OnPreferencesChanged;
    }

    /// <summary>Raised when what the menu item says or whether it shows changes.</summary>
    internal event Action? Changed;

    /// <summary>Quits the app into a ready update after Update now; the app's own quit unless a test gives another.</summary>
    internal Action<UpdateInstall>? Relaunch { get; set; }

    internal AsyncRelayCommand CheckNowCommand { get; }

    /// <summary>Update now: installs the release at once, downloading and checking it first if it is not ready.</summary>
    internal AsyncRelayCommand UpdateCommand { get; }

    internal AsyncRelayCommand MoveToApplicationsCommand { get; }

    internal RelayCommand GetInstallerCommand { get; }

    private RelayCommand OpenUpdateSiteCommand { get; }

    /// <summary>How this copy was installed, which says who updates a copy that cannot update itself; null where the app composed none.</summary>
    internal InstallRoute? Route { get; init; }

    /// <summary>Opens the download page for a copy unpacked from an archive, and a release's notes from What's new.</summary>
    internal IWebLauncher? Web { get; init; }

    /// <summary>Readies Move to Applications for a Mac copy on its disk image; null for any other copy.</summary>
    internal Func<UpdateInstall>? MoveToApplications { get; init; }

    internal RelayCommand WhatsNewCommand { get; }

    /// <summary>The notice's Disable automatic updates: turns Install updates automatically off, leaving Update now.</summary>
    internal RelayCommand DisableAutomaticUpdatesCommand { get; }

    internal RelayCommand DismissNoticeCommand { get; }

    internal UpdateState State
    {
        get => _state;
        private set
        {
            if (SetProperty(ref _state, value))
            {
                Refresh();
            }
        }
    }

    /// <summary>Whether the check at launch and every 24 hours is scheduled, as Settings' switch last said.</summary>
    internal bool ChecksAutomatically => _checksAutomatically;

    /// <summary>Settings › About's Install updates automatically, which the notice's Disable automatic updates turns off.</summary>
    internal bool InstallsAutomatically
    {
        get => _preferences.Current.InstallUpdatesAutomatically;
        set
        {
            if (value != _preferences.Current.InstallUpdatesAutomatically)
            {
                _preferences.Update(_preferences.Current with { InstallUpdatesAutomatically = value });
            }
        }
    }

    /// <summary>Whether this copy can update itself, so Settings offers the switches and Check now.</summary>
    internal bool CanUpdateItself => _updater is not null;

    /// <summary>Whether a later release is offered, whether or not Update now can install it, so Settings shows its notes in place of Check now.</summary>
    internal bool IsOffered => _state is UpdateState.Available or UpdateState.Ready or UpdateState.Refused;

    /// <summary>
    /// Whether Update now shows in the menu, the notice and Settings: a release is offered, unless only an administrator can
    /// install it here, which Update now would only refuse again.
    /// </summary>
    internal bool OffersUpdateNow => IsOffered && !(_state == UpdateState.Refused && _refusal == UpdateRefusal.NeedsAdministrator);

    /// <summary>Whether a verified update waits for Update now or a quit.</summary>
    internal bool IsReady => _state == UpdateState.Ready;

    /// <summary>Whether something is downloading, checking or installing, so Settings shows its progress.</summary>
    internal bool IsUpdating => _state is UpdateState.Preparing or UpdateState.Installing;

    /// <summary>Whether Check now shows, in place of Update now.</summary>
    internal bool OffersCheckNow => CanUpdateItself && !IsOffered && !IsUpdating;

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

    /// <summary>What the app menu's item says: Update to 1.0.1.</summary>
    internal string UpdateHeader => UseText.Version(Strings.UpdateToValue, OfferedVersion);

    /// <summary>The running version, as Settings' row names it.</summary>
    internal string VersionLabel => UseText.Version(Strings.KeypasteVersionValue, _updater?.Running.ToString() ?? Core.CoreInfo.Version);

    /// <summary>The release's line on what changed, while one is offered.</summary>
    internal string? Notes => IsOffered || IsUpdating ? _offer?.Notes : null;

    internal bool HasNotes => Notes is not null;

    /// <summary>Where updates stand, in a sentence.</summary>
    internal string Status => _state switch
    {
        UpdateState.Unavailable => CannotUpdateItself(Route),
        UpdateState.Moving => Strings.MovingKeypasteToApplications,
        UpdateState.MoveRefused => Strings.KeypasteCouldntMoveItselfToApplications,
        UpdateState.Checking => Strings.CheckingForUpdates,
        UpdateState.Current => _message ?? Strings.KeypasteIsUpToDate,
        UpdateState.CheckFailed => Strings.UpdateCheckFailed,
        UpdateState.Available => UseText.Version(Strings.KeypasteValueIsAvailable, OfferedVersion),
        UpdateState.Preparing => _progress.Stage == UpdateStage.Verifying
            ? UseText.Version(Strings.VerifyingKeypasteValue, OfferedVersion)
            : UseText.Version(Strings.DownloadingKeypasteValue, OfferedVersion),
        UpdateState.Ready => ReadyText + " " + InstallsWhen,
        UpdateState.Installing => Strings.RestartingKeypaste,
        UpdateState.Refused => Refused(_refusal),
        _ => Strings.UpdatesNotCheckedYet,
    };

    /// <summary>
    /// Whether the notice at the window's foot shows: a ready update, one its checks refused, one Update now found withdrawn,
    /// or the first start after one. A download that could not reach dl.keypaste.com says so only in Settings, since the next
    /// check tries again. Dismiss hides it until the next start.
    /// </summary>
    internal bool ShowsNotice => !_noticeDismissed && (_state switch
    {
        UpdateState.Ready => true,
        UpdateState.Refused => _refusal != UpdateRefusal.Unreachable,
        UpdateState.Current when _message is not null => true,
        _ => _justUpdated && !IsOffered && !IsUpdating,
    });

    internal bool ShowsReadyStrip => ShowsNotice && IsReady;

    internal bool ShowsResult => ShowsNotice && !IsReady;

    internal bool ResultIsWarning => _state == UpdateState.Refused || (_state == UpdateState.Current && _message is not null);

    // A refusal points to the fixed download page. Settings keeps the retry when one is allowed.
    internal string? ResultAction => !ShowsResult || Web is null ? null
        : _state == UpdateState.Refused ? Strings.OpenKeypasteCom
        : !ResultIsWarning && NoticeOffersWhatsNew ? Strings.WhatsNew : null;

    internal RelayCommand? ResultCommand => ResultAction is null ? null
        : _state == UpdateState.Refused ? OpenUpdateSiteCommand : WhatsNewCommand;

    /// <summary>What the notice says.</summary>
    internal string NoticeText => _state switch
    {
        UpdateState.Ready => ReadyText,
        UpdateState.Refused => Refused(_refusal),
        UpdateState.Current when _message is not null => _message,
        _ when _justUpdated => UseText.Version(Strings.UpdatedToValue, _updater?.Running.ToString() ?? string.Empty),
        _ => string.Empty,
    };

    /// <summary>The release's line on what changed under "Updated to …", while the feed still names the running version.</summary>
    internal string? NoticeNotes => _justUpdated && !IsOffered && !ResultIsWarning ? _updatedNotes : null;

    /// <summary>Whether the notice offers Update now, as its last link.</summary>
    internal bool NoticeOffersUpdateNow => IsReady && OffersUpdateNow;

    /// <summary>Whether the notice offers Disable automatic updates: a ready update while a quit would install it.</summary>
    internal bool NoticeOffersDisable => IsReady && InstallsAutomatically;

    /// <summary>Whether the notice offers What's new.</summary>
    internal bool NoticeOffersWhatsNew => _state is not UpdateState.Refused && WhatsNewVersion is not null;

    /// <summary>
    /// The one answer to whether a quit now installs the ready update unasked: both of Settings' switches on, 48 hours since
    /// this computer first found the release, and the most recent check answered within <see cref="LastCheckFresh"/>, still
    /// offering it.
    /// </summary>
    /// <remarks>A later mode that holds every request, such as local-only, answers here too, leaving the settings as they are.</remarks>
    internal bool MayInstallAtQuit => QuitInstall() is { Possible: true, Confirmed: true } install && install.From <= _clock.GetUtcNow();

    private string OfferedVersion => _offer?.Version.ToString() ?? string.Empty;

    private string ReadyText => _message ?? UseText.Version(Strings.KeypasteValueIsReady, OfferedVersion);

    private SemanticVersion? WhatsNewVersion => _state switch
    {
        UpdateState.Available or UpdateState.Ready or UpdateState.Refused or UpdateState.Preparing => _offer?.Version,
        _ when _justUpdated => _updater?.Running,
        _ => null,
    };

    /// <summary>When a quit installs the ready update, or that only Update now does, from what <see cref="MayInstallAtQuit"/> reads.</summary>
    private string InstallsWhen => QuitInstall() switch
    {
        { Possible: false } => Strings.ItInstallsWhenYouChooseUpdateNow,
        { Confirmed: false } => Strings.ItInstallsWhenYouQuitKeypasteAfterTheNextCheck,
        { From: var from } when from > _clock.GetUtcNow() => UseText.InstallsAfter(from, _clock.GetUtcNow()),
        _ => Strings.ItInstallsWhenYouQuitKeypaste,
    };

    /// <summary>
    /// Whether a quit can install the ready update at all (both switches on, the release found here), whether the most recent
    /// check confirms it now, and from when its 48 hours allow it.
    /// </summary>
    private (bool Possible, bool Confirmed, DateTimeOffset From) QuitInstall()
    {
        if (_staged is not { } staged
            || _state != UpdateState.Ready
            || _preferences.Current is not { CheckForUpdates: true, InstallUpdatesAutomatically: true, UpdateFound: { } found }
            || !string.Equals(found.Version, staged.Version.ToString(), StringComparison.Ordinal))
        {
            return (false, false, DateTimeOffset.MaxValue);
        }

        var confirmed = _lastCheckOffered == staged.Version && _clock.GetUtcNow() - _lastCheckAt < LastCheckFresh;
        return (true, confirmed, found.At + InstallAtQuitAfter);
    }

    /// <summary>The CHANGELOG section of <paramref name="version"/>, its address built from the version alone (T-67).</summary>
    internal static Uri WhatsNewAddress(SemanticVersion version) =>
        new($"{ChangelogAddress}#{version.ToString().Replace(".", string.Empty, StringComparison.Ordinal)}");

    /// <summary>Starts the automatic checks if Settings' switch is on, and follows the switch from then on.</summary>
    internal void Start()
    {
        if (_updater is null)
        {
            return;
        }

        var installed = _preferences.Current.UpdateInstalled;

        if (installed is not null)
        {
            // An update that did not take leaves the old version running, which says nothing of it.
            _justUpdated = string.Equals(installed, _updater.Running.ToString(), StringComparison.Ordinal);
            _preferences.KeepUpdateRecords(_preferences.Current.UpdateFound, null);
        }

        if (!_preferences.Current.CheckForUpdates)
        {
            _updater.ClearStaging();
        }

        _started = true;
        Follow(_preferences.Current.CheckForUpdates, FirstCheck);
        Refresh();
    }

    /// <summary>At the app's quit: starts what installs the ready update once the app has ended, when <see cref="MayInstallAtQuit"/> says so.</summary>
    /// <param name="processId">The app's process, which the install waits for.</param>
    /// <returns>Whether the update will install.</returns>
    internal bool InstallAtQuit(int processId)
    {
        if (_finished || !MayInstallAtQuit || _staged is not { } staged)
        {
            return false;
        }

        Finish(staged, processId, reopen: false);
        return true;
    }

    /// <summary>After Update now or Move to Applications: starts what puts the update or the moved copy in place once the app has ended, and then opens it.</summary>
    /// <param name="install">The ready update or move.</param>
    /// <param name="processId">The app's process, which quits next.</param>
    /// <remarks>Called only once the quit is certain, after any question the quit asks.</remarks>
    internal void FinishAndReopen(UpdateInstall install, int processId)
    {
        ArgumentNullException.ThrowIfNull(install);

        if (_finished)
        {
            return;
        }

        if (_staged is { } staged && ReferenceEquals(staged.Install, install))
        {
            Finish(staged, processId, reopen: true);
        }
        else if (ReferenceEquals(_readiedMove, install))
        {
            _finished = true;
            _readiedMove = null;
            install.Finish(processId, reopen: true);
        }
    }

    public void Dispose()
    {
        _preferences.Changed -= OnPreferencesChanged;
        _timer?.Dispose();
        _ending.Cancel();
        _ending.Dispose();
        _updater?.Dispose();
    }

    private void Finish((SemanticVersion Version, UpdateInstall Install) staged, int processId, bool reopen)
    {
        _finished = true;
        _preferences.KeepUpdateRecords(_preferences.Current.UpdateFound, staged.Version.ToString());
        staged.Install.Finish(processId, reopen);
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        if (_started)
        {
            Follow(_preferences.Current.CheckForUpdates, TimeSpan.Zero);
        }

        Refresh();
    }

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
        if (_updater is null || _state is UpdateState.Checking or UpdateState.Preparing or UpdateState.Installing)
        {
            return;
        }

        var before = _state;

        // A ready update stays drawn as ready while a later check confirms it.
        if (before != UpdateState.Ready)
        {
            State = UpdateState.Checking;
        }

        UpdateCheck check;

        try
        {
            check = await _updater.CheckAsync(_ending.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await TakeAsync(check, before).ConfigureAwait(true);
    }

    /// <summary>Acts on one check: keeps, readies, replaces or drops the release it offers.</summary>
    private async Task TakeAsync(UpdateCheck check, UpdateState before)
    {
        // A check that comes back once Update now has begun the quit changes nothing.
        if (_finished || _state == UpdateState.Installing)
        {
            return;
        }

        if (!check.Answered)
        {
            // A quit installs only what the most recent check offered, so a check that reached nothing holds the install back.
            _lastCheckOffered = null;
            State = before is UpdateState.Available or UpdateState.Ready or UpdateState.Refused ? before : UpdateState.CheckFailed;
            return;
        }

        if (_justUpdated && check.Named is { } named && named.Version == _updater!.Running)
        {
            _updatedNotes = named.Notes;
        }

        _offer = check.Offer;
        _lastCheckOffered = check.Offer?.Version;
        _lastCheckAt = _clock.GetUtcNow();
        _message = null;

        if (check.Offer is not { } offer)
        {
            // Nothing offered, as after a withdrawal: what was staged for it goes.
            Drop();
            _preferences.KeepUpdateRecords(null, _preferences.Current.UpdateInstalled);
            State = UpdateState.Current;
            return;
        }

        if (_preferences.Current.UpdateFound is not { } found || !string.Equals(found.Version, offer.Version.ToString(), StringComparison.Ordinal))
        {
            _preferences.KeepUpdateRecords(new FoundRelease(offer.Version.ToString(), _clock.GetUtcNow()), _preferences.Current.UpdateInstalled);
        }

        if (_staged is { } staged)
        {
            if (staged.Version == offer.Version)
            {
                State = UpdateState.Ready;
                Refresh();
                return;
            }

            Drop();
        }

        if (!_preferences.Current.CheckForUpdates)
        {
            // With the automatic checks off nothing downloads until Update now.
            State = UpdateState.Available;
            return;
        }

        await PrepareAsync(offer).ConfigureAwait(true);
    }

    private async Task<bool> PrepareAsync(UpdateFeed offer)
    {
        _refusal = null;
        _progress = new UpdateProgress(UpdateStage.Downloading, 0);
        State = UpdateState.Preparing;
        UpdateInstall install;

        try
        {
            install = await _updater!.PrepareAsync(offer, new Reported(this), _ending.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (install.Refusal is { } refusal)
        {
            _refusal = refusal;
            State = UpdateState.Refused;
            return false;
        }

        _staged = (offer.Version, install);
        State = UpdateState.Ready;
        return true;
    }

    private void Drop()
    {
        _staged = null;
        _updater?.ClearStaging();
    }

    private async Task UpdateAsync()
    {
        if (_updater is null || _offer is not { } offer || !IsOffered)
        {
            return;
        }

        if (_state != UpdateState.Ready)
        {
            // Readying reads the feed again before anything downloads.
            if (!await PrepareAsync(offer).ConfigureAwait(true))
            {
                return;
            }
        }
        else if (!await StillOfferedAsync().ConfigureAwait(true))
        {
            return;
        }

        if (_staged is not { } staged)
        {
            return;
        }

        _progress = new UpdateProgress(UpdateStage.Installing);
        State = UpdateState.Installing;
        Relaunch?.Invoke(staged.Install);
    }

    /// <summary>
    /// Update now on a ready update reads the feed once more: a withdrawn release does not install, and a newer one is readied
    /// in its place, saying so; when the feed cannot be reached, the ready update, already checked, installs as asked.
    /// </summary>
    private async Task<bool> StillOfferedAsync()
    {
        var staged = _staged!.Value;
        _progress = new UpdateProgress(UpdateStage.Installing);
        State = UpdateState.Installing;
        UpdateCheck check;

        try
        {
            check = await _updater!.CheckAsync(_ending.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        if (!check.Answered || check.Offer?.Version == staged.Version)
        {
            if (check.Answered)
            {
                _lastCheckOffered = staged.Version;
                _lastCheckAt = _clock.GetUtcNow();
            }

            return true;
        }

        State = UpdateState.Ready;
        await TakeAsync(check, UpdateState.Ready).ConfigureAwait(true);

        if (check.Offer is null)
        {
            _message = Strings.UpdateRefusedNoLongerOffered;
        }
        else if (_state == UpdateState.Ready)
        {
            _message = UseText.Version(Strings.ANewerKeypasteValueIsReadyInstead, check.Offer.Version.ToString());
        }

        _noticeDismissed = false;
        Refresh();
        return false;
    }

    private void OpenWhatsNew()
    {
        if (WhatsNewVersion is { } version)
        {
            Open(WhatsNewAddress(version));
        }
    }

    private void Refresh()
    {
        OnPropertyChanged(string.Empty);
        CheckNowCommand.NotifyCanExecuteChanged();
        UpdateCommand.NotifyCanExecuteChanged();
        MoveToApplicationsCommand.NotifyCanExecuteChanged();
        WhatsNewCommand.NotifyCanExecuteChanged();
        OpenUpdateSiteCommand.NotifyCanExecuteChanged();
        DisableAutomaticUpdatesCommand.NotifyCanExecuteChanged();
        Changed?.Invoke();
    }

    private void OpenDownloadPage() => Open(InstallRoute.DownloadPage);

    private void Open(Uri address)
    {
#pragma warning disable RS0030 // The download page from Get the installer, or a release's notes from What's new, each at the person's click.
        _ = Web?.OpenAsync(address);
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

    /// <summary>
    /// Takes back what the quit was for when the person chose not to quit after all, as at a received share's question: a
    /// readied move's copy is removed and Settings offers the move again, and an update Update now began is ready again.
    /// </summary>
    internal void StayedOpen()
    {
        if (_state == UpdateState.Installing && !_finished && _staged is not null)
        {
            State = UpdateState.Ready;
            return;
        }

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
        InstalledBy.Apt => "apt",
        _ => "dnf",
    };

    private void Report(UpdateProgress progress) => _post(() =>
    {
        if (_state == UpdateState.Preparing)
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
        UpdateRefusal.NeedsAdministrator => Strings.UpdateRefusedNeedsAdministrator,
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

    public Task<UpdateInstall> PrepareAsync(UpdateFeed offer, IProgress<UpdateProgress>? progress, CancellationToken ct) => updater.PrepareAsync(offer, progress, ct);

    public void ClearStaging() => updater.ClearStaging();

    public void Dispose() => updater.Dispose();
}
