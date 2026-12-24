using System.Globalization;
using System.Runtime.CompilerServices;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Recent;
using Keypaste.Core.Settings;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;

namespace Keypaste.Desktop.ViewModels.Settings;

/// <summary>
/// Settings' sections that are not screens of their own: General, This vault, Browser and Account.
/// </summary>
/// <remarks>
/// Every change is written immediately and applied immediately — there is no Save button and no way
/// to leave the screen with a setting that looks changed but is not. Shortening the idle timeout
/// re-arms the session on the spot rather than at the next lock.
/// </remarks>
internal sealed partial class SettingsViewModel : ObservableObject, IDisposable, IHoldsDraft
{
    private const string _translocatedNote =
        "This copy runs from the disk image or from a temporary copy macOS made, and is gone once it's ejected or quits. Move keypaste to Applications and open it from there to link it.";

    private readonly AppVaultSession _session;
    private readonly string? _home;
    private readonly DesktopPreferences _preferences;
    private readonly IVaultFilePicker? _picker;

    private AppSettings _settings;
    private IdleChoice _idle;
    private IdleChoice _clearCopied;
    private IdleChoice _hideRevealed;
    private LogKeepChoice _keepLog;
    private ExpiryReminderChoice _expiryReminder;
    private bool _stayInTray;
    private bool? _openAtLogin;
    private bool _exporting;
    private CliLinkStatus? _cliStatus;
    private IReadOnlyList<AgentVaultChoice>? _agentVaultChoices;
    private IReadOnlyList<RecentVault>? _recentVaults;
    private IReadOnlyList<SearchShortcutChoice>? _searchShortcutChoices;

    internal SettingsViewModel(
        AppVaultSession session,
        string? home,
        DesktopPreferences preferences,
        IVaultFilePicker? picker = null,
        Func<SecretBuffer, Task<PasteOutcome>>? paste = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(preferences);

        _session = session;
        _home = home;
        _preferences = preferences;
        _picker = picker;

        // The preferences the app was composed from, not a second read of the same file: what is
        // shown here is what is in force.
        _settings = preferences.Current;
        _stayInTray = preferences.StaysInTray;

        ClearCopiedChoices = ChoicesFor(OfferedClears, _settings.ClearCopiedSeconds);
        _clearCopied = ClearCopiedChoices.Single(choice => choice.Seconds == _settings.ClearCopiedSeconds);
        HideRevealedChoices = ChoicesFor(OfferedHides, _settings.HideRevealedSeconds);
        _hideRevealed = HideRevealedChoices.Single(choice => choice.Seconds == _settings.HideRevealedSeconds);
        IdleChoices = ChoicesFor(Offered, _settings.IdleTimeoutSeconds);
        _idle = IdleChoices.Single(choice => choice.Seconds == _settings.IdleTimeoutSeconds);
        KeepLogChoices = KeepChoicesFor(_settings.KeepLogDays);
        _keepLog = KeepLogChoices.Single(choice => choice.Days == _settings.KeepLogDays);
        ExpiryReminderChoices = ReminderChoicesFor(_settings.ExpiryReminderDays);
        _expiryReminder = ExpiryReminderChoices.Single(choice => choice.Days == _settings.ExpiryReminderDays);
        CertificateWarningChoices = ChoicesOf(OfferedCertificateWarnings, _settings.CertificateWarningDays);
        _certificateWarning = CertificateWarningChoices.Single(choice => choice.Days == _settings.CertificateWarningDays);

        UseThisVaultCommand = new RelayCommand(() => ChooseAgentVault(_session.VaultPath!), () => !IsThisVaultChosen && _session.VaultPath is not null);
        ExportCommand = new AsyncRelayCommand(ExportAsync, () => !_exporting && _picker is not null);
        Access = new VaultAccessViewModel(session, home, picker, paste) { Toast = Tell };
        OwnRuns = new OwnRunsViewModel(session) { Toast = Tell };
        LinkCliCommand = new AsyncRelayCommand(LinkCliAsync, () => OffersCliLink && !IsCliLinking);
        BeginReplaceCliCommand = new RelayCommand(
            () => IsConfirmingCliReplace = true,
            () => OffersCliReplace && !IsConfirmingCliReplace && !IsCliLinking);
        ConfirmReplaceCliCommand = new AsyncRelayCommand(ReplaceCliAsync, () => IsConfirmingCliReplace && !IsCliLinking);
        CancelReplaceCliCommand = new RelayCommand(
            () => IsConfirmingCliReplace = false,
            () => IsConfirmingCliReplace && !IsCliLinking);
    }

    /// <summary>The unlocked vaults This vault's picker offers, or none where one vault is open.</summary>
    internal IReadOnlyList<VaultChoice> VaultChoices { get; init; } = [];

    /// <summary>Whether This vault starts with a picker of the vault it shows.</summary>
    internal bool OffersVaultChoice => VaultChoices.Count > 1;

    /// <summary>The vault This vault shows; choosing another shows that vault's settings through <see cref="ShowVault"/>.</summary>
    internal VaultChoice? ShownVault
    {
        get => VaultChoices.FirstOrDefault(choice => ReferenceEquals(choice.Vault, _session));
        set
        {
            if (value?.Vault is { } vault && !ReferenceEquals(vault, _session))
            {
                ShowVault?.Invoke(value);
            }
        }
    }

    /// <summary>Shows another vault's settings, set by the shell.</summary>
    internal Action<VaultChoice>? ShowVault { get; init; }

    /// <summary>Changing the vault's master password and keyfile.</summary>
    internal VaultAccessViewModel Access { get; }

    /// <inheritdoc/>
    public string? UnsavedDraft => Access.UnsavedDraft;

    /// <summary>
    /// The timeouts every vault is offered. There is deliberately no "never".
    /// </summary>
    /// <remarks>
    /// A "never" option would be the one setting everybody chose the first time the countdown
    /// interrupted them, and it would turn off the idle lock altogether. Eight hours
    /// covers a working day, which is the honest version of the same wish.
    /// </remarks>
    internal static IReadOnlyList<IdleChoice> Offered { get; } =
    [
        new(60, "1 minute"),
        new(5 * 60, "5 minutes"),
        new(15 * 60, "15 minutes"),
        new(30 * 60, "30 minutes"),
        new(60 * 60, "1 hour"),
        new(8 * 60 * 60, "8 hours"),
    ];

    /// <summary>
    /// What this screen's list shows: <see cref="Offered"/>, plus the timeout in force when the
    /// file asked for a number none of them names.
    /// </summary>
    /// <remarks>
    /// A hand-edited <c>idle_timeout_seconds</c> is honoured and named rather than snapped to the
    /// nearest offering. Snapping the label would put a number on the screen that the vault is not
    /// using; snapping the session would discard a legitimate edit; rewriting the file to match the list would clobber it. Whatever
    /// the file asked for, <see cref="AppSettings.IdleTimeoutSeconds"/> has already clamped it into
    /// a range that locks.
    /// </remarks>
    internal IReadOnlyList<IdleChoice> IdleChoices { get; }

    /// <summary>The part of this screen in view.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsGeneral), nameof(ShowsThisVault), nameof(ShowsLockingAndPrivacy), nameof(ShowsBrowser), nameof(ShowsAccount), nameof(ShowsAbout))]
    [NotifyPropertyChangedFor(nameof(SectionHeading), nameof(SectionSubheading))]
    internal partial PlaceSection Section { get; set; } = SettingsSectionChoice.General;

    partial void OnSectionChanged(PlaceSection value)
    {
        SectionIsOpen = true;

        if (value == SettingsSectionChoice.ThisVault)
        {
            OwnRuns.Refresh();
        }
    }

    /// <summary>Whether the part in view stands where a narrow window would otherwise show the list of parts.</summary>
    [ObservableProperty]
    internal partial bool SectionIsOpen { get; set; } = true;

    internal bool ShowsGeneral => Section == SettingsSectionChoice.General;

    /// <summary>The person's own runs this vault lets through unasked.</summary>
    internal OwnRunsViewModel OwnRuns { get; }

    internal bool ShowsThisVault => Section == SettingsSectionChoice.ThisVault;

    internal bool ShowsLockingAndPrivacy => Section == SettingsSectionChoice.LockingAndPrivacy;

    internal bool ShowsBrowser => Section == SettingsSectionChoice.Browser;

    internal bool ShowsAccount => Section == SettingsSectionChoice.Account;

    internal bool ShowsAbout => Section == SettingsSectionChoice.About;

    /// <summary>The open section's name in its header: the vault's for This vault, keypaste's for About, else the section's own.</summary>
    internal string? SectionHeading =>
        Section == SettingsSectionChoice.ThisVault ? VaultName
        : Section == SettingsSectionChoice.About ? "keypaste"
        : null;

    /// <summary>The one line under the open section's name: whose it is, or what it holds.</summary>
    internal string SectionSubheading =>
        Section == SettingsSectionChoice.General ? Strings.KeypasteOnThisComputer
        : Section == SettingsSectionChoice.ThisVault ? ThisVaultLine
        : Section == SettingsSectionChoice.LockingAndPrivacy ? Strings.ForEveryVaultOnThisComputer
        : Section == SettingsSectionChoice.Browser ? Strings.BrowsersThatCanFillLoginsFromThisVault
        : Section == SettingsSectionChoice.Account ? Account?.Email is { Length: > 0 } email && Account.IsSignedIn ? email : Strings.YourAccountMakesShareLinks
        : Section == SettingsSectionChoice.About ? UseText.Version(CoreInfo.Version)
        : string.Empty;

    /// <summary>This vault's line: how many items the vault holds, and that it is a KeePass file, "341 items · KeePass file".</summary>
    private string ThisVaultLine => _session.Unlocked is { } vault
        ? UseText.Items(vault.ReadEntries().Count) + " · " + Strings.KeePassFile
        : Strings.KeePassFile;

    /// <summary>The vault This vault shows, by its file's name.</summary>
    internal string VaultName => _session.VaultPath is { } path ? Path.GetFileNameWithoutExtension(path) : Strings.ThisVault;

    /// <summary>Where the vault's file is, for This vault's Location row.</summary>
    internal string VaultLocation => _session.VaultPath is { } path ? Core.Approval.FolderAllowPrompt.ShownFolder(path, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) : string.Empty;

    /// <summary>Shows the file it is given in its folder; null where the shell can show none, and the row offers nothing.</summary>
    internal Func<string, Task<bool>>? ShowFile { get; init; }

    internal bool OffersShowInFolder => ShowFile is not null && _session.VaultPath is not null;

    /// <summary>Show in Finder, in the words of the system the app runs on.</summary>
#pragma warning disable CA1822 // A binding needs an instance's property.
    internal string ShowInFolderLabel => DrawnSystem.Current switch
    {
        DesktopSystem.MacOS => Strings.ShowInFinder,
        DesktopSystem.Windows => Strings.ShowInFileExplorer,
        _ => Strings.ShowInFolder,
    };

    /// <summary>The commit this copy was built from, or null where the build recorded none and About leaves the row out.</summary>
    internal string? Build => CoreInfo.Commit;
#pragma warning restore CA1822

    internal bool ShowsThisCopy => Updates is not null || Build is not null;

    [RelayCommand]
    private async Task ShowInFolderAsync()
    {
        if (ShowFile is { } show && _session.VaultPath is { } path)
        {
            await show(path).ConfigureAwait(true);
        }
    }

    /// <summary>Opens Diagnostics, About's screen of its own; null where the shell composed none.</summary>
    internal Action? OpenDiagnostics { get; init; }

    [RelayCommand]
    private void ShowDiagnostics() => OpenDiagnostics?.Invoke();

    /// <summary>The keypaste account share links on keypaste.com need; null where the shell composed none.</summary>
    internal AccountViewModel? Account { get; init; }

    /// <summary>How long the app may sit untouched.</summary>
    internal IdleChoice Idle
    {
        get => _idle;
        set
        {
            if (Take(ref _idle, value, settings => settings with { IdleTimeoutSeconds = value.Seconds }))
            {
                _session.IdleTimeout = TimeSpan.FromSeconds(value.Seconds);
            }
        }
    }

    /// <summary>How long a copied value may stay on the clipboard; there is no "never", as for <see cref="Offered"/>. Read each time, so a screen shows them in the language in force.</summary>
    internal static IReadOnlyList<IdleChoice> OfferedClears =>
        [.. new[] { 10, AppSettings.DefaultClearCopiedSeconds, 30, AppSettings.MaximumClearCopiedSeconds }.Select(seconds => new IdleChoice(seconds, Label(seconds)))];

    /// <summary>What this screen's list shows: <see cref="OfferedClears"/>, plus the time in force when <c>app.toml</c> names another.</summary>
    internal IReadOnlyList<IdleChoice> ClearCopiedChoices { get; }

    /// <summary>How long a copied value stays on the clipboard, from the next copy on.</summary>
    internal IdleChoice ClearCopied
    {
        get => _clearCopied;
        set
        {
            Take(ref _clearCopied, value, settings => settings with { ClearCopiedSeconds = value.Seconds });
        }
    }

    /// <summary>How long a revealed value may stay shown; there is no "never". Read each time, so a screen shows them in the language in force.</summary>
    internal static IReadOnlyList<IdleChoice> OfferedHides =>
        [.. new[] { 15, 30, AppSettings.DefaultHideRevealedSeconds, AppSettings.MaximumHideRevealedSeconds }.Select(seconds => new IdleChoice(seconds, Label(seconds)))];

    /// <summary>What this screen's list shows: <see cref="OfferedHides"/>, plus the time in force when <c>app.toml</c> names another.</summary>
    internal IReadOnlyList<IdleChoice> HideRevealedChoices { get; }

    /// <summary>How long a revealed value stays shown, from the next reveal on.</summary>
    internal IdleChoice HideRevealed
    {
        get => _hideRevealed;
        set
        {
            Take(ref _hideRevealed, value, settings => settings with { HideRevealedSeconds = value.Seconds });
        }
    }

    /// <summary>What says this computer sleeps or its screen locked; none offers both locks.</summary>
    internal ISystemAway? Away { get; init; }

    /// <summary>Whether this system says it is going to sleep; a switch that could do nothing is left out.</summary>
    internal bool OffersLockOnSleep => Away is null or { TellsSleep: true };

    /// <summary>Whether this system says its screen locked; a switch that could do nothing is left out.</summary>
    internal bool OffersLockWithScreen => Away is null or { TellsScreenLock: true };

    /// <summary>Whether every vault locks as the computer goes to sleep.</summary>
    internal bool LockOnSleep
    {
        get => _settings.LockOnSleep;
        set
        {
            if (_settings.LockOnSleep != value)
            {
                Persist(settings => settings with { LockOnSleep = value });
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Whether every vault locks when the screen locks.</summary>
    internal bool LockWithScreen
    {
        get => _settings.LockWithScreen;
        set
        {
            if (_settings.LockWithScreen != value)
            {
                Persist(settings => settings with { LockWithScreen = value });
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The periods the agent log may be kept for, never under 30 days; read each time, so a screen shows them in the language in force.</summary>
    internal static IReadOnlyList<LogKeepChoice> OfferedLogKeeps =>
    [
        new(90, Strings.LogKeptNinetyDays),
        new(AuditRetention.DefaultDays, Strings.LogKeptOneYear),
        new(2 * AuditRetention.DefaultDays, Strings.LogKeptTwoYears),
        new(AuditRetention.Forever, Strings.LogKeptForever),
    ];

    /// <summary>What this screen's list shows: <see cref="OfferedLogKeeps"/>, plus the period in force when <c>app.toml</c> names another.</summary>
    internal IReadOnlyList<LogKeepChoice> KeepLogChoices { get; }

    /// <summary>How long the vault's owner keeps the agent log, applied at its next compaction.</summary>
    internal LogKeepChoice KeepLog
    {
        get => _keepLog;
        set
        {
            Take(ref _keepLog, value, settings => settings with { KeepLogDays = value.Days });
        }
    }

    /// <summary>How many days before an item expires Recommendations may list it; read each time, so a screen shows them in the language in force.</summary>
    internal static IReadOnlyList<ExpiryReminderChoice> OfferedExpiryReminders =>
    [
        new(0, Strings.ExpiryReminderOff),
        new(7, Strings.ExpiryReminderSevenDays),
        new(AppSettings.DefaultExpiryReminderDays, Strings.ExpiryReminderFourteenDays),
        new(30, Strings.ExpiryReminderThirtyDays),
    ];

    /// <summary>What this screen's list shows: <see cref="OfferedExpiryReminders"/>, plus the days in force when <c>app.toml</c> names others.</summary>
    internal IReadOnlyList<ExpiryReminderChoice> ExpiryReminderChoices { get; }

    /// <summary>How many days before an item expires Recommendations lists it, applied at once.</summary>
    internal ExpiryReminderChoice ExpiryReminder
    {
        get => _expiryReminder;
        set
        {
            Take(ref _expiryReminder, value, settings => settings with { ExpiryReminderDays = value.Days });
        }
    }

    /// <summary>How many days before a certificate expires its row may warn; read each time, so a screen shows them in the language in force.</summary>
    internal static IReadOnlyList<ExpiryReminderChoice> OfferedCertificateWarnings =>
    [
        new(0, Strings.ExpiryReminderOff),
        new(14, Strings.ExpiryReminderFourteenDays),
        new(AppSettings.DefaultCertificateWarningDays, Strings.ExpiryReminderThirtyDays),
        new(60, Strings.SixtyDays),
        new(90, Strings.NinetyDays),
    ];

    /// <summary>What this screen's list shows: <see cref="OfferedCertificateWarnings"/>, plus the days in force when <c>app.toml</c> names others.</summary>
    internal IReadOnlyList<ExpiryReminderChoice> CertificateWarningChoices { get; }

    private ExpiryReminderChoice _certificateWarning;

    /// <summary>How many days before a certificate expires its row turns the warning colour, applied to items opened from now on.</summary>
    internal ExpiryReminderChoice CertificateWarning
    {
        get => _certificateWarning;
        set
        {
            Take(ref _certificateWarning, value, settings => settings with { CertificateWarningDays = value.Days });
        }
    }

    /// <summary>Whether Windows supports the request to hide keypaste from screen capture.</summary>
    internal bool OffersHideFromCapture { get; init; } = CaptureExclusion.IsOffered;

    internal CaptureWarning CaptureWarning { get; init; } = new();

    /// <summary>Changing this preference requests the new display affinity for each open window.</summary>
    internal bool HideFromCapture
    {
        get => _settings.HideFromCapture;
        set
        {
            if (_settings.HideFromCapture != value)
            {
                Persist(settings => settings with { HideFromCapture = value });
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Whether macOS draws the rail and the sidebar over its vibrancy; only macOS has it to reduce.</summary>
    public static bool OffersReduceTransparency => OperatingSystem.IsMacOS();

    /// <summary>Settings › General's Reduce transparency: the rail and the sidebar drawn solid, as they always are on Windows and Linux.</summary>
    internal bool ReduceTransparency
    {
        get => _settings.ReduceTransparency;
        set
        {
            if (_settings.ReduceTransparency != value)
            {
                Persist(settings => settings with { ReduceTransparency = value });
                OnPropertyChanged();
            }
        }
    }

    /// <summary>Shows Settings anew after a change was refused, or once a file that couldn't be read has been; set by the shell.</summary>
    internal Action? ShowAgain { get; init; }

    /// <summary>What Offline mode does, or why keypaste is offline without the person having chosen it.</summary>
    internal string OfflineModeNote => _preferences.IsUnread ? Strings.OfflineSinceSettingsCantBeRead : Strings.NothingIsSentOverTheInternet;

    /// <summary>Settings › General's Offline mode: nothing is sent over the internet while it is on, whatever the other settings say.</summary>
    internal bool OfflineMode
    {
        get => _settings.OfflineMode;
        set
        {
            if (_settings.OfflineMode != value)
            {
                Persist(settings => settings with { OfflineMode = value });
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The app's updates, which General's Updates section draws; null where the app composed none.</summary>
    internal AppUpdates? Updates { get; init; }

    /// <summary>Settings › About's Check for updates automatically: a check at launch and every 24 hours.</summary>
    internal bool CheckForUpdates
    {
        get => _settings.CheckForUpdates;
        set
        {
            if (_settings.CheckForUpdates != value)
            {
                Persist(settings => settings with { CheckForUpdates = value });
                OnPropertyChanged();
                OnPropertyChanged(nameof(InstallUpdatesHeldOff));
            }
        }
    }

    /// <summary>Whether Install updates automatically is held off, and says why, because Check for updates automatically is off.</summary>
    internal bool InstallUpdatesHeldOff => Updates?.CanUpdateItself == true && !CheckForUpdates;

    /// <summary>Settings › About's Install updates automatically: a ready update installs at a quit 48 hours after this computer found it.</summary>
    internal bool InstallUpdates
    {
        get => _settings.InstallUpdatesAutomatically;
        set
        {
            if (_settings.InstallUpdatesAutomatically != value)
            {
                Persist(settings => settings with { InstallUpdatesAutomatically = value });
                OnPropertyChanged();
            }
        }
    }

    /// <summary>The words for where the app stays: the menu bar on macOS, the tray elsewhere.</summary>
#pragma warning disable CA1822
    internal string StayInTrayLabel => OperatingSystem.IsMacOS()
        ? Strings.KeepInMenuBar
        : Strings.KeepInTray;
#pragma warning restore CA1822

    /// <summary>Whether closing the window leaves the app in the menu bar or tray, its open vaults unlocked, rather than quitting.</summary>
    internal bool StayInTray
    {
        get => _stayInTray;
        set
        {
            if (_stayInTray != value && Persist(settings => settings with { StayInTray = value }))
            {
                _stayInTray = value;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>Browser fill: pairing a browser and the pairings the vault holds; null where nothing answers browsers.</summary>
    internal BrowserFillViewModel? BrowserFill { get; init; }

    internal bool HasBrowserFill => BrowserFill is not null;

    /// <summary>Browser fill's browsers, each turned on and off as keypaste's host; null where the shell lists none.</summary>
    internal BrowserHostsViewModel? BrowserHosts { get; init; }

    internal bool HasBrowserHosts => BrowserHosts is not null;

    /// <summary>The entry that opens the app at login, or null where Settings offers none.</summary>
    internal ILoginItem? Login { get; init; }

    internal bool OpenAtLoginSupported => Login is not null;

    /// <summary>Whether the app opens at login, or will once the system's settings allow it; read from the platform's own entry, which is the only record of it.</summary>
    internal bool OpenAtLogin
    {
        get => _openAtLogin ??= IsOpenAtLoginOn();
        set
        {
            if (Login is null || value == OpenAtLogin)
            {
                return;
            }

            var done = value ? Login.Enable() : Login.Disable();
            _openAtLogin = IsOpenAtLoginOn();
            OnPropertyChanged();
            OnPropertyChanged(nameof(OpenAtLoginNote));
            OnPropertyChanged(nameof(HasOpenAtLoginNote));

            if (!done)
            {
                Toast?.Invoke((value, Login.RunsFromTemporaryLocation) switch
                {
                    (true, true) => "This copy runs from the disk image or from a temporary copy macOS made. Move keypaste to Applications, open it from there, then turn on Open at login.",
                    (true, false) => "keypaste could not add itself to what opens at login. Try again, or add it in your system's login items.",
                    (false, _) => "keypaste could not remove itself from what opens at login. Try again, or remove it in your system's login items.",
                }, ToastTone.Warning);
            }
        }
    }

    /// <summary>What still stands between the switch and a start at login: macOS's Login Items waiting for the person's yes.</summary>
    internal string OpenAtLoginNote => Login?.AwaitsApproval == true ? Strings.OpenAtLoginAwaitsApproval : string.Empty;

    internal bool HasOpenAtLoginNote => OpenAtLoginNote.Length > 0;

    private bool IsOpenAtLoginOn() => Login is { } login && (login.IsEnabled || login.AwaitsApproval);

    /// <summary>The chord that searches keypaste from any app, which General chooses; null where the app composes none.</summary>
    internal SearchShortcut? SearchShortcut { get; init; }

    internal bool OffersSearchShortcut => SearchShortcut is not null;

    /// <summary>Whether the pop-up can be changed: not where the desktop gives an app no system-wide chord.</summary>
    internal bool SearchShortcutChangeable => SearchShortcut is { Unavailable: null };

    /// <summary>Off, then this platform's chords, the default first.</summary>
    internal IReadOnlyList<SearchShortcutChoice> SearchShortcutChoices => _searchShortcutChoices ??=
        SearchShortcut is { } shortcut
            ? [new(GlobalChord.OffText, Strings.Off), .. GlobalChord.Offered(shortcut.Mac).Select(chord => new SearchShortcutChoice(chord.Text, ShortcutText.Global(chord, shortcut.Mac)))]
            : [];

    /// <summary>The chord in force, or Off; choosing one writes it and registers it at once.</summary>
    internal SearchShortcutChoice? SearchShortcutChoice
    {
        get => SearchShortcut is { } shortcut
            ? SearchShortcutChoices.FirstOrDefault(choice => string.Equals(choice.Text, shortcut.Chosen?.Text ?? GlobalChord.OffText, StringComparison.Ordinal))
            : null;
        set
        {
            if (value is not null && SearchShortcut is not null && !Equals(value, SearchShortcutChoice))
            {
                Persist(settings => settings with { SearchShortcut = value.Text });
                OnPropertyChanged();
                OnPropertyChanged(nameof(SearchShortcutShown));
                OnPropertyChanged(nameof(SearchShortcutName));
                OnPropertyChanged(nameof(SearchShortcutNote));
                OnPropertyChanged(nameof(HasSearchShortcutNote));
            }
        }
    }

    /// <summary>Why the chosen chord does nothing, which stays on screen, or nothing while it works or is off.</summary>
    internal string SearchShortcutNote => SearchShortcut switch
    {
        { State: SearchShortcutState.Unavailable, Unavailable: { } reason } => reason,
        { State: SearchShortcutState.Taken, Chosen: { } chord } shortcut =>
            $"Another app or the system already uses {ShortcutText.Global(chord, shortcut.Mac)}, so it does nothing here. Choose other keys.",
        _ => string.Empty,
    };

    internal bool HasSearchShortcutNote => SearchShortcutNote.Length > 0;

    /// <summary>The vaults General's pop-up offers agents and the CLI: this computer's recent and open vaults, and None while none is chosen.</summary>
    internal IReadOnlyList<AgentVaultChoice> AgentVaultChoices => _agentVaultChoices ??= ReadAgentVaultChoices();

    /// <summary>Whether the default vault is a choice: with one answer it is said, not offered.</summary>
    internal bool OffersAgentVaultChoice => AgentVaultChoices.Count > 1;

    /// <summary>The vault agents and the CLI use without <c>--vault</c>; choosing one writes it at once.</summary>
    internal AgentVaultChoice? AgentVault
    {
        get => AgentVaultChoices.FirstOrDefault(choice => ChosenVault.Same(choice.Path, ChosenVault.Read(_home)))
            ?? AgentVaultChoices.FirstOrDefault(choice => choice.Path is null);
        set
        {
            if (value?.Path is { } path && !ChosenVault.Same(path, ChosenVault.Read(_home)))
            {
                ChooseAgentVault(path);
            }
        }
    }

    /// <summary>Makes the unlocked vault the one agents and the CLI use without <c>--vault</c>.</summary>
    internal RelayCommand UseThisVaultCommand { get; }

    internal bool IsThisVaultChosen => ChosenVault.Same(ChosenVault.Read(_home), _session.VaultPath);

    private List<AgentVaultChoice> ReadAgentVaultChoices()
    {
        var chosen = ChosenVault.Read(_home);
        List<string> paths = [.. new[] { chosen, _session.VaultPath }.OfType<string>()];
        paths.AddRange(VaultChoices.Select(choice => choice.Vault?.VaultPath).OfType<string>());
        paths.AddRange(RecentList.Select(recent => recent.Path));

        List<AgentVaultChoice> choices = chosen is null ? [new(null, Strings.NoneWord)] : [];
        foreach (var path in paths.Where(path => !choicesHave(path)))
        {
            choices.Add(new(path, Path.GetFileNameWithoutExtension(path)));
        }

        return choices;

        bool choicesHave(string path) => choices.Exists(choice => ChosenVault.Same(choice.Path, path));
    }

    /// <summary>How many vaults keypaste remembers having opened on this computer.</summary>
    internal string RecentVaultsCount => RecentList.Count switch
    {
        0 => Strings.NoneWord,
        var count => UseText.Vaults(count),
    };

    internal bool HasRecentVaults => RecentList.Count > 0;

    /// <summary>The recent-vaults file, read once for the screen and again after Settings writes it.</summary>
    private IReadOnlyList<RecentVault> RecentList => _recentVaults ??= RecentVaults.Load(KeypasteHome.RecentPath(_home));

    /// <summary>The clipboard the shell hook's line is copied through; none copies nothing.</summary>
    internal Clipboard.ClipboardCountdown? Clipboard { get; init; }

    /// <summary>The shell this person uses, whose hook line General shows.</summary>
    internal ShellKind HookShell { get; init; } = ShellHookLine.Current(Environment.GetEnvironmentVariable("SHELL"), OperatingSystem.IsWindows());

    /// <summary>The line that loads a project folder's stage into this person's terminal, for them to add to their shell's file.</summary>
    internal string ShellHookText => ShellHookLine.For(HookShell);

    /// <summary>Whether a terminal can't run keypaste yet, so the hook's line would fail until the command is linked.</summary>
    internal bool ShellHookNeedsLink => CliStatus is { NeedsLink: true };

    /// <summary>The hook row's line: Link first while a terminal can't run keypaste, then the line to add.</summary>
    internal string ShellHookStatus => ShellHookNeedsLink ? Resources.Strings.LinkKeypasteBeforeTheShellHook : ShellHookText;

    /// <summary>Where <see cref="ShellHookText"/> goes, and what it does.</summary>
    internal string ShellHookNote => UseText.ShellHookNote(ShellHookLine.File(HookShell));

    /// <summary>Copies <see cref="ShellHookText"/>, plainly: it holds no value.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyShellHook))]
    private async Task CopyShellHookAsync()
    {
        if (Clipboard is { } clipboard)
        {
            await clipboard.CopyPlainAsync(ShellHookText, Resources.Strings.ShellHook).ConfigureAwait(true);
        }
    }

    private bool CanCopyShellHook() => !ShellHookNeedsLink;

    /// <summary>This app's <c>keypaste</c>, whose folder the line for a person without an administrator's password puts on <c>PATH</c>; null where none is known.</summary>
    internal string? CliProgram { get; init; }

    /// <summary>Whether Link is offered where it asks for an administrator's password, as macOS does, so the line for the person's own shell file is offered beside it.</summary>
    internal bool OffersCliPathLine => OperatingSystem.IsMacOS() && OffersCliLink && CliProgram is not null;

    /// <summary>The line that puts this app's <c>keypaste</c> on <c>PATH</c>, for the person to add to their own shell's file.</summary>
    internal string CliPathLine
    {
        get
        {
            if (CliProgram is not { } program)
            {
                return string.Empty;
            }

            // The program's own folder, its separators kept: Path.GetDirectoryName would rewrite a Mac path's slashes on another system.
            var end = program.LastIndexOfAny(['/', Path.DirectorySeparatorChar]);
            return PathLine(end > 0 ? program[..end] : program, HookShell);
        }
    }

    /// <summary>Where <see cref="CliPathLine"/> goes; keypaste never edits that file.</summary>
    internal string CliPathLineNote => UseText.AddThisLineTo(ShellHookLine.File(HookShell));

    /// <summary>Copies <see cref="CliPathLine"/>, plainly: it holds no value.</summary>
    [RelayCommand]
    private async Task CopyCliPathLineAsync()
    {
        if (Clipboard is { } clipboard && CliPathLine.Length > 0)
        {
            await clipboard.CopyPlainAsync(CliPathLine, Strings.NoAdministratorPassword).ConfigureAwait(true);
        }
    }

    /// <summary>The line that puts <paramref name="folder"/> at the end of <c>PATH</c>, in <paramref name="shell"/>'s syntax, the folder single-quoted so nothing in it is read as shell.</summary>
    internal static string PathLine(string folder, ShellKind shell)
    {
        var quoted = "'" + folder.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

        return shell switch
        {
            ShellKind.Fish => $"fish_add_path --append {quoted}",
            ShellKind.PowerShell => $"$env:PATH += ':' + '{folder.Replace("'", "''", StringComparison.Ordinal)}'",
            _ => $"export PATH=\"$PATH\":{quoted}",
        };
    }

    /// <summary>Links the <c>keypaste</c> a terminal runs to this app's own, or null where Settings offers no link (Windows, and an app with no <c>keypaste</c> beside it).</summary>
    internal ICliLink? CliLink { get; init; }

    internal bool CliLinkSupported => CliLink is not null;

    /// <summary>What a terminal's <c>keypaste</c> is now.</summary>
    internal string CliLinkText => CliStatus switch
    {
        null => string.Empty,
        { State: CliLinkState.ThisCopy, EarlierCopy: null } status => $"A terminal runs this app's keypaste from {status.LinkPath}.",
        { State: CliLinkState.ThisCopy } status => $"{status.LinkPath} runs this app's keypaste.",
        { State: CliLinkState.OtherCopy } status => $"{status.LinkPath} runs keypaste from {status.LinkedTo}.",
        { State: CliLinkState.Foreign, LinkedTo: { } target } status => $"{status.LinkPath} is another program, not this app's keypaste. It links to {target}.",
        { State: CliLinkState.Foreign } status => $"{status.LinkPath} is another program, not this app's keypaste.",
        { State: CliLinkState.Absent, ThisCopyAt: { } place } => $"A terminal runs this app's keypaste from {place}.",
        { } status => $"Link this app's keypaste at {status.LinkPath} so a terminal can run it.{AdministratorNote(status)}",
    };

    /// <summary>What stands in the way of a terminal finding this app's <c>keypaste</c>, or nothing.</summary>
    internal string CliLinkNote
    {
        get
        {
            if (CliStatus is not { } status)
            {
                return string.Empty;
            }

            List<string> notes = [];

            if (status.Translocated)
            {
                notes.Add(_translocatedNote);
            }

            if (status is { State: CliLinkState.Foreign, BackupExists: true })
            {
                notes.Add(BackupTaken(status.LinkPath, status.BackupPath));
            }

            if (status.EarlierCopy is { } earlier)
            {
                notes.Add(
                    $"A terminal may run {earlier} instead, if its folder comes before {Path.GetDirectoryName(status.LinkPath)} on PATH. " +
                    "Move or delete it so a terminal runs this app's keypaste.");
            }

            if (!status.DirectoryOnPath)
            {
                notes.Add(
                    $"{Path.GetDirectoryName(status.LinkPath)} is not on PATH yet. Most Linux desktops add it " +
                    "at your next login; otherwise add it to PATH in your shell's startup file.");
            }

            return string.Join(' ', notes);
        }
    }

    internal bool HasCliLinkNote => CliLinkNote.Length > 0;

    /// <summary>Whether Link is offered: nothing is at the path, or another copy's link is, unless a terminal already runs this copy from elsewhere.</summary>
    internal bool OffersCliLink => CliStatus is { State: CliLinkState.Absent or CliLinkState.OtherCopy, Translocated: false } and not { State: CliLinkState.Absent, ThisCopyAt: not null };

    /// <summary>Whether Replace is offered: something keypaste did not write is at the path, and nothing is at its backup's.</summary>
    internal bool OffersCliReplace => CliStatus is { State: CliLinkState.Foreign, BackupExists: false, Translocated: false };

    /// <summary>Whether a link or a replacement is under way, which on macOS lasts until the person answers the system's dialog.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LinkCliCommand), nameof(BeginReplaceCliCommand), nameof(ConfirmReplaceCliCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelReplaceCliCommand))]
    internal partial bool IsCliLinking { get; private set; }

    /// <summary>Whether the confirmation that names what Replace moves is showing.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginReplaceCliCommand), nameof(ConfirmReplaceCliCommand), nameof(CancelReplaceCliCommand))]
    internal partial bool IsConfirmingCliReplace { get; private set; }

    /// <summary>What Replace moves and where it keeps it.</summary>
    internal string CliReplacePrompt => CliStatus is { } status
        ? $"Replace {status.LinkPath} with this app's keypaste? The file there now is kept as {status.BackupPath}.{AdministratorNote(status)}"
        : string.Empty;

    internal AsyncRelayCommand LinkCliCommand { get; }

    /// <summary>Shows the confirmation; nothing moves until <see cref="ConfirmReplaceCliCommand"/>.</summary>
    internal RelayCommand BeginReplaceCliCommand { get; }

    internal AsyncRelayCommand ConfirmReplaceCliCommand { get; }

    internal RelayCommand CancelReplaceCliCommand { get; }

    // Read when the row is first shown and again after each link or replacement.
    private CliLinkStatus? CliStatus => _cliStatus ??= CliLink?.Read();

    /// <summary>Writes an exact encrypted copy of the open vault where the person says.</summary>
    internal AsyncRelayCommand ExportCommand { get; }

#pragma warning disable CA1822
    internal string CloseHelp => Strings.ClosingTheWindowKeepsKeypasteRunning;
#pragma warning restore CA1822

    /// <summary>Where what an action here did is said: the window's floating notice.</summary>
    internal Action<string, ToastTone>? Toast { get; init; }

    private void Tell(string said, ToastTone tone) => Toast?.Invoke(said, tone);

    /// <summary>Asks where, then has the core write the copy.</summary>
    /// <remarks>
    /// <c>internal</c> for <see cref="UnlockViewModel.UnlockAsync"/>'s reason. The suggested name
    /// only saves typing; every refusal is <see cref="Vault.ExportTo"/>'s.
    /// </remarks>
    internal async Task ExportAsync()
    {
        if (_exporting || _picker is null || _session.VaultPath is not { } path)
        {
            return;
        }

        var stem = Path.GetFileNameWithoutExtension(path);
        var today = _session.Clock.GetLocalNow().ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        if (await _picker.PickExportDestinationAsync($"{stem}-copy-{today}.kdbx").ConfigureAwait(true) is not { } destination)
        {
            return;
        }

        _exporting = true;
        ExportCommand.NotifyCanExecuteChanged();

        try
        {
            // A vault unlocked while the picker was open is not the one the person chose to copy.
            var write = await _session.WriteAsync(
                vault =>
                {
                    if (!PathIdentity.SameFile(vault.Path, path))
                    {
                        return false;
                    }

                    vault.ExportTo(destination);
                    return true;
                },
                _ => false,
                DroppedEdit.Nothing).ConfigureAwait(true);

            Toast?.Invoke(write.Outcome switch
            {
                WriteOutcome.NothingToSave when write.Value => $"An encrypted copy is at {destination}. It opens with this vault's master password.",
                WriteOutcome.NothingToSave or WriteOutcome.Locked => "The vault locked before the copy was made. Nothing was written. Unlock it, then try again.",
                WriteOutcome.ChangedOnDisk when write.Merged => write.Problem("export again")!,
                WriteOutcome.ChangedOnDisk => "The vault file changed since it was unlocked. Reload to see it, then export.",
                _ => write.Reason!,
            }, write is { Outcome: WriteOutcome.NothingToSave, Value: true } ? ToastTone.Success : ToastTone.Warning);
        }
        finally
        {
            _exporting = false;
            ExportCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>Zeroes whatever the access form holds; the shell calls this on lock and on leaving.</summary>
    public void Dispose()
    {
        Access.Dispose();
        BrowserFill?.Dispose();
        Account?.Dispose();
    }

    private void ChooseAgentVault(string path)
    {
        var chosen = ChosenVault.Choose(_home, path, onlyIfNone: false);
        Toast?.Invoke(chosen switch
        {
            ChooseOutcome.Chosen => $"Agents and the keypaste CLI now use {Path.GetFileNameWithoutExtension(path)} when no --vault is given.",
            ChooseOutcome.Unreadable => $"{KeypasteHome.SettingsPath(_home)} could not be read, so it was left as it is. Fix or delete it, then choose again.",
            ChooseOutcome.Unrecordable => "This vault's path holds a quote, a control character or a backslash, which app.toml cannot record. Move or rename the vault.",
            _ => $"{KeypasteHome.SettingsPath(_home)} could not be written, so nothing changed. Check that you can write to it, then choose again.",
        }, chosen == ChooseOutcome.Chosen ? ToastTone.Success : ToastTone.Warning);

        _agentVaultChoices = null;
        OnPropertyChanged(nameof(AgentVaultChoices));
        OnPropertyChanged(nameof(OffersAgentVaultChoice));
        OnPropertyChanged(nameof(AgentVault));
        OnPropertyChanged(nameof(IsThisVaultChosen));
        UseThisVaultCommand.NotifyCanExecuteChanged();
    }

    private static string AdministratorNote(CliLinkStatus status) =>
        OperatingSystem.IsMacOS() && !status.Translocated ? " macOS asks for an administrator's password." : string.Empty;

    private static string BackupTaken(string linkPath, string backupPath) =>
        $"{backupPath} already exists, so keypaste replaces nothing. Move or delete it to replace {linkPath}.";

    private async Task LinkCliAsync()
    {
        if (CliLink is { } link)
        {
            TellCliLink(link, await ChangeCliLinkAsync(link.Link).ConfigureAwait(true));
        }
    }

    /// <summary>Whether a terminal runs this app's <c>keypaste</c> from the link keypaste wrote: General's switch, which links when turned on and removes the link when turned off.</summary>
    internal bool IsCliLinked
    {
        get => CliStatus is { State: CliLinkState.ThisCopy };
        set
        {
            if (value != IsCliLinked && !IsCliLinking && CliLink is { } link)
            {
                _ = value ? LinkCliCommand.ExecuteAsync(null) : UnlinkCliAsync(link);
            }
        }
    }

    /// <summary>Whether General's switch is offered: a link can be written or removed, and nothing keypaste didn't write is in its way.</summary>
    internal bool OffersCliSwitch => CliLinkSupported && (IsCliLinked || OffersCliLink);

    /// <summary>The path a terminal finds keypaste through, which the switch links.</summary>
    internal string CliLinkPath => CliStatus?.LinkPath ?? string.Empty;

    private async Task UnlinkCliAsync(ICliLink link)
    {
        var result = await ChangeCliLinkAsync(link.Unlink).ConfigureAwait(true);
        if (result.Outcome is CliLinkOutcome.Removed)
        {
            Toast?.Invoke($"{link.LinkPath} no longer runs this app's keypaste.", ToastTone.Success);
        }
        else
        {
            TellCliLink(link, result);
        }
    }

    /// <summary>Opens Remove keypaste's confirmation over the window; null where this app can't remove itself.</summary>
    internal Action? AskRemoval { get; init; }

    internal bool OffersRemoval => AskRemoval is not null;

    [RelayCommand]
    private void Remove() => AskRemoval?.Invoke();

    /// <summary>The keys Search from any app answers to, as Change's menu lists them.</summary>
    internal string SearchShortcutShown => SearchShortcutChoice?.Label ?? string.Empty;

    /// <summary>Change's name for a screen reader: the setting and the keys it answers to now, "Search from any app, ⇧⌘K".</summary>
    internal string SearchShortcutName => $"{Strings.SearchFromAnyApp}, {SearchShortcutShown}";

    /// <summary>Change's menu: one of the offered keys, or Off.</summary>
    [RelayCommand]
    private void ChooseSearchShortcut(SearchShortcutChoice choice) => SearchShortcutChoice = choice;

    private async Task ReplaceCliAsync()
    {
        if (CliLink is { } link)
        {
            var result = await ChangeCliLinkAsync(link.Replace).ConfigureAwait(true);
            IsConfirmingCliReplace = false;
            TellCliLink(link, result);
        }
    }

    private async Task<CliLinkResult> ChangeCliLinkAsync(Func<CliLinkResult> change)
    {
        IsCliLinking = true;

        try
        {
            return await Task.Run(change).ConfigureAwait(true);
        }
        finally
        {
            _cliStatus = CliLink?.Read();
            IsCliLinking = false;
            OnPropertyChanged(nameof(CliStatus));
            OnPropertyChanged(nameof(CliLinkText));
            OnPropertyChanged(nameof(CliLinkNote));
            OnPropertyChanged(nameof(CliReplacePrompt));
            OnPropertyChanged(nameof(OffersCliLink));
            OnPropertyChanged(nameof(IsCliLinked));
            OnPropertyChanged(nameof(OffersCliSwitch));
            OnPropertyChanged(nameof(CliLinkPath));
            OnPropertyChanged(nameof(OffersCliPathLine));
            OnPropertyChanged(nameof(OffersCliReplace));
            OnPropertyChanged(nameof(HasCliLinkNote));
            OnPropertyChanged(nameof(ShellHookNeedsLink));
            OnPropertyChanged(nameof(ShellHookStatus));
            CopyShellHookCommand.NotifyCanExecuteChanged();
            LinkCliCommand.NotifyCanExecuteChanged();
            BeginReplaceCliCommand.NotifyCanExecuteChanged();
        }
    }

    private void TellCliLink(ICliLink link, CliLinkResult result) => Toast?.Invoke(
        CliLinkMessage(link, result),
        result.Outcome switch
        {
            CliLinkOutcome.Linked or CliLinkOutcome.Replaced => ToastTone.Success,
            CliLinkOutcome.Cancelled => ToastTone.Information,
            _ => ToastTone.Warning,
        });

    private static string CliLinkMessage(ICliLink link, CliLinkResult result) => result switch
    {
        { Outcome: CliLinkOutcome.Linked } => $"{link.LinkPath} now runs this app's keypaste.",
        { Outcome: CliLinkOutcome.Replaced } => $"{link.LinkPath} now runs this app's keypaste; the old file is {link.BackupPath}.",
        { Outcome: CliLinkOutcome.Cancelled } => "Nothing was linked.",
        { Refusal: CliLinkRefusal.BackupExists } => BackupTaken(link.LinkPath, link.BackupPath),
        { Refusal: CliLinkRefusal.NotKeypaste } => $"{link.LinkPath} changed before keypaste linked it, so it was left as it is.",
        { Refusal: CliLinkRefusal.Translocated } => _translocatedNote,
        { Refusal: CliLinkRefusal.UnsafeProgram } => $"keypaste could not link {link.LinkPath}: this app's path holds a line break. Move the app to a path without one.",
        _ => $"keypaste could not link {link.LinkPath}: {result.Reason?.TrimEnd('.')}. Correct that, then link again.",
    };

    /// <summary>Whether "Forget them all" is waiting on its confirmation.</summary>
    [ObservableProperty]
    internal partial bool IsConfirmingForgetAll { get; private set; }

    [RelayCommand]
    private void AskForgetAll() => IsConfirmingForgetAll = true;

    [RelayCommand]
    private void CancelForgetAll() => IsConfirmingForgetAll = false;

    /// <summary>Empties the recent-vaults list, having been confirmed.</summary>
    [RelayCommand]
    private void ForgetAll()
    {
        IsConfirmingForgetAll = false;
        RecentVaults.Save(KeypasteHome.RecentPath(_home), []);
        _recentVaults = null;
        Toast?.Invoke("The recent vaults list is empty.", ToastTone.Success);
        OnPropertyChanged(nameof(RecentVaultsCount));
        OnPropertyChanged(nameof(HasRecentVaults));
    }

    /// <summary>Takes a change and writes it, saying so only when it could not.</summary>
    /// <returns>Whether the change is in force; one that could not be written still is, for this run.</returns>
    private bool Persist(Func<AppSettings, AppSettings> change)
    {
        var assumed = _preferences.IsUnread;

        if (_preferences.Update(change) is { } why)
        {
            Toast?.Invoke(why, ToastTone.Warning);

            if (why == DesktopPreferences.NotRead)
            {
                ShowAgain?.Invoke();
                return false;
            }
        }

        _settings = _preferences.Current;

        if (assumed)
        {
            ShowAgain?.Invoke();
        }

        return true;
    }

    /// <summary>Takes a choice from a list, which shows the one in force again when it was refused.</summary>
    /// <returns>Whether it is in force now and was not before.</returns>
    private bool Take<T>(ref T inForce, T? value, Func<AppSettings, AppSettings> change, [CallerMemberName] string? name = null)
        where T : class
    {
        if (value is null || value.Equals(inForce))
        {
            return false;
        }

        var taken = Persist(change);

        if (taken)
        {
            inForce = value;
        }

        OnPropertyChanged(name);
        return taken;
    }

    /// <summary>The offered periods, widened by the one in force if it is not among them, forever last.</summary>
    private static IReadOnlyList<LogKeepChoice> KeepChoicesFor(int days)
    {
        if (OfferedLogKeeps.Any(choice => choice.Days == days))
        {
            return OfferedLogKeeps;
        }

        return
        [
            .. OfferedLogKeeps
                .Append(new LogKeepChoice(days, UseText.Days(days)))
                .OrderBy(choice => choice.Days == AuditRetention.Forever)
                .ThenBy(choice => choice.Days),
        ];
    }

    /// <summary>The offered reminders, widened by the one in force if it is not among them.</summary>
    private static IReadOnlyList<ExpiryReminderChoice> ReminderChoicesFor(int days) => ChoicesOf(OfferedExpiryReminders, days);

    /// <summary>The offered days, widened by the ones in force if they are not among them.</summary>
    private static IReadOnlyList<ExpiryReminderChoice> ChoicesOf(IReadOnlyList<ExpiryReminderChoice> offered, int days) =>
        offered.Any(choice => choice.Days == days)
            ? offered
            : [.. offered.Append(new ExpiryReminderChoice(days, UseText.Days(days))).OrderBy(choice => choice.Days)];

    /// <summary>The offered times, widened by the one in force if it is not among them.</summary>
    private static IReadOnlyList<IdleChoice> ChoicesFor(IReadOnlyList<IdleChoice> offered, int seconds)
    {
        foreach (var choice in offered)
        {
            if (choice.Seconds == seconds)
            {
                return offered;
            }
        }

        var widened = new List<IdleChoice>(offered) { new(seconds, Label(seconds)) };
        widened.Sort((left, right) => left.Seconds.CompareTo(right.Seconds));

        return widened;
    }

    /// <summary>Names a number of seconds the way the offered labels read.</summary>
    private static string Label(int seconds)
    {
        var parts = new List<string>(3);

        if (seconds / 3600 is var hours and > 0)
        {
            parts.Add(UseText.Hours(hours));
        }

        if (seconds % 3600 / 60 is var minutes and > 0)
        {
            parts.Add(UseText.Minutes(minutes));
        }

        if (seconds % 60 is var rest and > 0)
        {
            parts.Add(UseText.Seconds(rest));
        }

        return parts.Count > 0 ? string.Join(' ', parts) : UseText.Seconds(seconds);
    }
}
