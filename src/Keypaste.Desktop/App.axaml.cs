using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recent;
using Keypaste.Core.Removal;
using Keypaste.Core.Terms;
using Keypaste.Core.Updates;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.HardwareKeys;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.Theme.Controls;
using Keypaste.Desktop.Theme.Patterns;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Generator;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Suggestions;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Generator;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Desktop;

/// <summary>
/// The application object, and the one place the app's objects are constructed.
/// </summary>
/// <remarks>
/// There is no dependency-injection container. Composition is a handful of objects built by hand in
/// one method, which is what <c>CliContext.CreateDefault</c> already does on the other side of this
/// repository and is easier to follow than a container for something this size.
/// </remarks>
internal sealed partial class App : Application, IDisposable
{
    private AppVaultSession? _session;
    private IQuickUnlockKeys? _quickUnlockKeys;
    private bool _quickUnlockComposed;
    private AppAuthority? _authority;
    private OpenVaults? _vaults;
    private UnansweredRequests? _unanswered;
    private SaveNotices? _saves;
    private Task? _ending;
    private DesktopPreferences? _preferences;
    private HiddenSuggestions? _hiddenSuggestions;
    private readonly CaptureWarning _captureWarning = new();
    private CaptureExclusion? _captureExclusion;
    private WindowPictures? _pictures;
    private TermsGate? _terms;
    private TermsAgreementWindow? _agreeing;
    private ISystemAway? _away;
    private AwayLock? _awayLock;
    private ActivityWatch? _activity;
    private Shortcuts? _shortcuts;
    private AppCommands? _commands;
    private NativeMenu? _appMenu;
    private readonly LegalTextOpener _licences = new();
    private Action<UnlockViewModel>? _afterLock;
    private MainWindow? _window;
    private UnlockViewModel? _unlock;
    private ShellViewModel? _shell;

    private Generators? _generators;
    private GeneratorWindows? _generatorWindows;

    // When Generate password was asked for from the menu bar or tray with every vault locked, or null.
    private long? _generateOnceOpen;
    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private AppTray? _tray;
    private SearchShortcut? _searchShortcut;
    private int _ownReopens;
    private long _openedAgainAt;
    private AppUpdates? _updates;
    private BrowserHostWatch? _browserWatch;
    private RaisedNotice? _browserTaken;
    private readonly List<Core.Browser.HostCheck> _browsersUnsaid = [];
    private bool _windowWasShown;
    private int _locks;
    private IActivatableLifetime? _activatable;
    private IDisposable? _reopen;
    private WaitingList? _waitingList;
    private RequestedUnlock? _requested;
    private ISystemNotifications? _notifications;
    private (string Path, string? Keyfile, int? HardwareKeySlot)? _openNext;
    private HandedLink? _heldLink;
    private int _unlockScreens;

    // The log a request that waited for a locked vault and was refused is recorded in.
    private Core.Audit.AuditLog? _waitingLog;
    private bool _shuttingDown;
    private bool _quitting;

    // Set only by the person's own quit (the menus, the quit chord, the tray, closing the window), never by a logout or a system shutdown.
    private bool _quitByPerson;
    private bool _quitAfterRemoval;
    private bool _loginNews;

    private readonly List<ClipboardCountdown> _copies = [];
    private bool _clearingCopies;
    private bool _lockedAll;
    private bool _crashed;
    private Core.Settings.WindowLayout? _untouchedLayout;
    private const string _scrollBarsAutoHide = "KpScrollBarsAutoHide";

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        _ = FontWeights.Pin(this, FontManager.Current);
        LightDismiss.Install();
        ChoiceWheel.Install();
        TextCopies.Install();
        ListRow.Install();

        if (OperatingSystem.IsLinux())
        {
            ListRowChanges.Install();
        }

        if (ReadingDirection.Of(CultureInfo.CurrentUICulture) == FlowDirection.RightToLeft)
        {
            Styles.Insert(0, ReadingDirectionStyles.RightToLeftWindows());
        }

        if (OperatingSystem.IsWindows())
        {
            Styles.Add(WindowsCaptionButtons.FullHeight());
        }
        else if (OperatingSystem.IsLinux())
        {
            Styles.Add(LinuxCaptionButtons.Circles());
        }

        // macOS reads the app menu once, as the platform starts and before Launch, so it is made here and filled there.
        if (OperatingSystem.IsMacOS())
        {
            _appMenu = new NativeMenu();
            NativeMenu.SetMenu(this, _appMenu);
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // Only the app's start composes crash reports, and before anything can throw on the UI thread its exception is
        // made to lock, clear and quit; a test that launches the app in the shared test process sets no hook.
        if (Crashes is not null)
        {
            Dispatcher.UnhandledException += OnUnhandledException;
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = Environment.GetCommandLineArgs();
            Launch(desktop, LoginItems.StartsAtLogin(args), StartsForRequest(args));
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>
    /// Composes the app into a desktop lifetime: the session, the authority serving it, the main
    /// window and what quitting does.
    /// </summary>
    /// <param name="desktop">The lifetime the app runs in.</param>
    /// <param name="atLogin">A login entry marked this start, so the window opens without asking for the keyboard.</param>
    /// <param name="forRequest">A request found keypaste closed. Its unlock card or window depends on the vault it names in <see cref="HandedPath"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="desktop"/> is null.</exception>
    /// <remarks><c>internal</c> for the reason <see cref="Compose"/> is: a test runs what launch runs.</remarks>
    internal void Launch(IClassicDesktopStyleApplicationLifetime desktop, bool atLogin = false, bool forRequest = false)
    {
        ArgumentNullException.ThrowIfNull(desktop);

        var home = Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable);

        _preferences = Preferences ?? new DesktopPreferences(home);
        _hiddenSuggestions = new HiddenSuggestions(_preferences);
        var preferences = _preferences;

        // Before any window shows, so the first one is followed too.
        _captureExclusion = CaptureExclusion.IsOffered ? new CaptureExclusion(preferences, CaptureExclusion.OnWindows, _captureWarning.Report) : null;
        _pictures = new WindowPictures(ShowMinimizedIcon, WindowCover?.Invoke(), Clock);
        Mask.HideRevealedAfter = preferences.HidesRevealedAfter;
        _terms = new TermsGate(preferences) { Ask = AskTermsAsync };
        _notifications = Notifications ?? SystemNotifications.ForThisProcess();

        if (OperatingSystem.IsLinux())
        {
            _ = AskWhetherTrayHostsIconsAsync();
        }

        var requestNotices = new RequestNotices(_notifications, TimeProvider.System, () => desktop.Windows.Any(window => window.IsActive));
        var turns = new PromptTurns { Limits = preferences.Current.Requests };
        preferences.Changed += (_, _) => turns.Limits = preferences.Current.Requests;
        var prompts = new SharedPromptScreen(TimeProvider.System, turns)
        {
            CaptureWarning = _captureWarning,
            Keyboard = WindowKeyboard,
            LeavesKeyboard = () => preferences.KeepsTyping,
            AnswerKeys = () => _searchShortcut is { State: SearchShortcutState.Registered, Chosen: { } chord } shortcut ? ShortcutText.Global(chord, shortcut.Mac) : null,
        };
        var generators = new Generators(preferences, Clock) { ShowApp = OpenWindow, VaultName = session => _vaults?.NameAmongSeveral(session) };
        _generators = generators;
        var saves = new SaveNotices(TimeProvider.System, prompts, OpenWindow);
        _saves = saves;
        _unanswered = new UnansweredRequests { BringForward = () => _ = prompts.BringForward() };
        var waiting = new WaitingToUnlock(Clock, () => _vaults is { } open ? OpenWaitingLog(open.Home) : null, turns);

        // Each vault is served on its own pipe, every vault's prompts share one screen and one queue, and they lock together.
#pragma warning disable CA2000 // The open vaults own the session in view, and the authority each composes owns its session.
        _vaults = new OpenVaults(
            Compose(preferences, TimeProvider.System),
            () => NewSession(preferences, TimeProvider.System),
            (vaults, session) => new AppAuthority(
                session,
                Environment.GetEnvironmentVariable(ApproverEndpoint.EnvironmentVariable),
                () => new WindowApprovalChannel(
                    TimeProvider.System,
                    ApprovalLimits.Default.Window,
                    Unexpected,
                    requestNotices,
                    () => _window is { } window ? Clipboards(window) : NoClipboard.Instance,
                    prompts,
                    () => OpenVaults.NameShown(session),
                    new CardGenerator(generators, session, () => _shell?.Clipboard, () => _ = prompts.BringForward()),
                    SettingsFor(vaults, session, _unanswered)),
                AppAuthority.RequestLock(session, UiThread.Post),
                Unexpected,
                vaults.Turns,
                prompts,
                () => vaults.KeysBesides(session),
                vaults.Pairings,
                line: waiting,
                unanswered: _unanswered,
                saveEnded: saves.Tell),
            preferences,
            turns,

            // A page's list asks to bring keypaste forward: the window, a locked vault's unlock, New login in the site's vault, or the generator.
            ShowAskedAsync,
            ShowLoginAsync,
            (page, cancellationToken) => ShowOnUiThreadAsync(() => ShowGenerator(page), cancellationToken));
#pragma warning restore CA2000
        _session = _vaults.InView.Session;
        _authority = _vaults.InView.Authority;

        // While a vault is locked, the app that holds its home lists the requests waiting for its unlock.
        _requested = RequestedUnlockFor(_vaults);
        _waitingList = Claim is null ? null : WaitingListFor(_vaults, _requested, waiting);
        _vaults.Locked += OnLocked;
        _vaults.NotSavedAtLock += OnNotSavedAtLock;

        _session.Opened += (_, _) => RefreshTray();
        turns.Changed += (_, _) => RefreshTray();
        _unanswered.Changed += (_, _) => RefreshTray();

        InterfaceZoom.Set(_preferences.Current.ZoomPercent);
        InterfaceZoom.Changed += KeepWindowLayout;
        _window = new MainWindow { AppWindows = () => desktop.Windows };
        var hold = new KeyboardHold(_window, () => WindowKeyboard, Clock);
        hold.Changed += (_, _) =>
        {
            if (hold.IsHeld)
            {
                _requested?.WindowTaken();
            }

            _shell?.Toasts.IsInView = hold.IsHeld;
        };
        _window.AskForVibrancy(_preferences.ReduceTransparency);
        _window.Activated += (_, _) => _ = FollowScrollBarsAsync();
        _window.Activated += (_, _) =>
        {
            (_shell?.Content as SettingsViewModel)?.RefreshLogin();
            TellAboutLogin();
        };

        // A system sheet that unlocked the vault for a waiting request hands the focus to this window as the request's card appears.
        _window.Activated += (_, _) => prompts.ReclaimFocus();

        if (_preferences.Current.Window is { } left)
        {
            _window.Restore(left, fillsOnceActive: atLogin && OperatingSystem.IsWindows());
        }
        else
        {
            _window.PlaceFirst();
            _window.Opened += NoteUntouchedLayout;
            _window.MadeRoom += NoteUntouchedLayout;
        }

        _activity = Observe(_window, _vaults, TimeProvider.System, () => _shell?.ClearCountdown());

        // Work in the generator keeps the vault open, and Lock and Quit work from there too.
        _generatorWindows = new GeneratorWindows(generators, () => _window, made =>
        {
            var activity = Observe(made, _vaults, TimeProvider.System, () => _shell?.ClearCountdown());
            var chords = new Shortcuts(made, _commands!);
            made.Closed += (_, _) =>
            {
                activity.Dispose();
                chords.Dispose();
            };
        }, WindowKeyboard);
        _updates = new AppUpdates(UpdaterFor?.Invoke(KeypasteHome.Resolve(home), preferences.Internet), preferences, Clock, UiThread.Post)
        {
            Relaunch = QuitIntoUpdate,
            Route = RouteFor?.Invoke(),
            Web = WebLaunchers(_window),
            MoveToApplications = MoveFor?.Invoke() is { } move ? move.Prepare : null,
        };
        _window.ShowUpdates(_updates);
        _updates.Start();

        // After an uninstall that could not remove the app, the browsers it took keypaste out of stay that way until the person stays.
        if (!NotRemoved)
        {
            StartSettingUpBrowsers();
        }

        _commands = Commands(_window, _session, home);
        _shortcuts = new Shortcuts(_window, _commands);

        _away = AwayFor?.Invoke();
        _awayLock = _away is { } system ? WatchAway(system, _preferences, LockWhileAwayAsync) : null;

        // The menus: the menu bar and the Dock's on macOS, the titlebar's menu button elsewhere.
        if (_commands.Mac)
        {
            NativeMenu.SetMenu(_window, AppMenu.Bar(_commands.Menus));
            NativeDock.SetMenu(this, AppMenu.Native(_commands.Dock));

            if (_appMenu is { Items.Count: 0 })
            {
                AppMenu.Fill(_appMenu, _commands.AppMenu);
            }
        }
        else
        {
            _window.UseMenuButton(AppMenu.Flyout(_commands.AppMenu, _commands.Menus));
        }

        ShowUnlock(home);

        if (NotRemoved)
        {
            _unlock?.ShowAppStayed();
        }

        if (HandedPath is { } handed)
        {
            _unlock?.TakeHanded(handed);
        }

        if (HandedLink is { } link)
        {
            TakeLink(link);
        }

        _tray = new AppTray(
            this,
            OpenWindowAtPersonsAct,
            GenerateAtPersonsAct,
            LockAtPersonsAct,
            () => _vaults?.CanLock == true,
            () => _shell?.CanAdd != false,
            () => { OpenWindowAtPersonsAct(); _shell?.OpenSettings(SettingsSectionChoice.General); },
            Quit,
            () => AppTray.Status(_vaults is { } vaults ? [.. vaults.Unlocked.Select(vault => Path.GetFileNameWithoutExtension(vaults.PathOf(vault.Session) ?? string.Empty))] : []),
            () => turns.Requests + _unanswered.Aside);
        _tray.Show(_preferences.StaysInTray);
        _ = FollowTrayInkAsync();

        // The system raises this when its theme changes, the taskbar's or panel's with it.
        if (PlatformSettings is { } platform)
        {
            platform.ColorValuesChanged += OnColorValuesChanged;
        }

        _searchShortcut = GlobalShortcutFor is { } shortcut ? new SearchShortcut(shortcut(), _preferences, SearchAtPersonsAct) : null;
        _preferences.Changed += OnPreferencesChanged;
        _window.Closing += OnMainWindowClosing;

        _desktop = desktop;

        // macOS answers a Dock click or a second open of the app by reopening the running one.
        _activatable = TryGetFeature(typeof(IActivatableLifetime)) as IActivatableLifetime;

        if (_activatable is not null)
        {
            _activatable.Activated += OnActivated;
            LightDismiss.Follow(_activatable);
        }

        // A second start of this user's app in this home asks it to show the window instead.
        _reopen = Claim?.Listen(
            path => UiThread.InvokeAsync(() =>
            {
                ComeForwardForPerson();
                OpenWindow();

                if (path is not null && HandedLink.TryParse(path, out var link))
                {
                    TakeLink(link);
                }
                else if (path is not null)
                {
                    TakeHanded(path);
                }
            }),
            reason => Console.Error.WriteLine($"keypaste: another start of keypaste cannot reach this one: {reason}"));

        if (forRequest)
        {
            // Only the waiting request decides whether to show the card or the window (THREATS.md T-7).
            DockIcon?.Invoke(false);
            UiThread.Post(() => _requested?.Ask(HandedPath, forBrowser: false));
        }
        else if (!atLogin && FollowStart is { } follow)
        {
            // A macOS login item passes no flag. Wait for the launch event before asking for the keyboard.
            follow(by => UiThread.Post(() => ShowAtStart(by)));
        }
        else
        {
            // The lifetime shows the main window when it starts.
            var main = _window;
            desktop.MainWindow = main;
            DockIcon?.Invoke(true);
            main.ShowActivated = !atLogin;
            main.Opened += FirstWindowOpened;

            void FirstWindowOpened(object? sender, EventArgs e)
            {
                main.Opened -= FirstWindowOpened;
                main.ShowActivated = true;
                QueueLogin(atLogin);
            }
        }

        // A prompt window still open must not keep the vault served once the main window closes.
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        desktop.ShutdownRequested += OnShutdownRequested;
    }

    /// <summary>The commands of the menus and the window's chords, as <see cref="Launch"/> composed them.</summary>
    internal AppCommands? Menus => _commands;

    /// <summary>The authority of the vault in view <see cref="Launch"/> composed, or null before it or after quitting.</summary>
    internal AppAuthority? Authority => _authority;

    /// <summary>The vaults open in the app, as <see cref="Launch"/> composed them, or null before it or after quitting.</summary>
    internal OpenVaults? Vaults => _vaults;

    /// <summary>The menu bar or tray icon <see cref="Launch"/> composed.</summary>
    internal AppTray? Tray => _tray;

    /// <summary>The requests nobody answered in time, which the tray counts beside the line of cards.</summary>
    internal UnansweredRequests? Unanswered => _unanswered;

    /// <summary>The requests waiting for a locked vault's unlock; none unless <see cref="Claim"/> is held, or after quitting.</summary>
    internal WaitingList? WaitingList => _waitingList;

    /// <summary>The system-wide chord the search shortcut registers; this platform's when <c>Program</c> starts the app, none unless a test gives one.</summary>
    internal Func<IGlobalShortcut>? GlobalShortcutFor { get; init; }

    /// <summary>What says this computer sleeps or its screen locked; null where the launch gives none, as every test's does unless it gives a double.</summary>
    internal Func<ISystemAway>? AwayFor { get; init; }

    /// <summary>The running copy's updater, given keypaste's home; Core's when <c>Program</c> starts the app, none unless a test gives one, so no test reaches dl.keypaste.com.</summary>
    internal Func<string, InternetAccess, IAppUpdater?>? UpdaterFor { get; init; }

    /// <summary>The websites' icons an unlocked vault shows; the icon library's when <c>Program</c> starts the app, none unless a test gives them, so no test reaches icons.notinferred.com.</summary>
    internal Func<DesktopPreferences, SiteIconLimits, TimeProvider, Action<Action>, Func<IReadOnlyList<AppVaultSession>>, SiteIcons>? SiteIconsFor { get; init; }

    private readonly SiteIconLimits _siteIconLimits = new();

    private IReadOnlyList<AppVaultSession> OpenSessions() => [.. _vaults?.Unlocked.Select(vault => vault.Session) ?? []];

    /// <summary>How the running copy was installed, which Settings names when it can't update itself; Core's when <c>Program</c> starts the app.</summary>
    internal Func<InstallRoute>? RouteFor { get; init; }

    /// <summary>Move to Applications for a Mac copy on its disk image; Core's when <c>Program</c> starts the app, none unless a test gives one.</summary>
    internal Func<MoveToApplications?>? MoveFor { get; init; }

    /// <summary>The app's updates, which the app menu and Settings draw; none before launch or after quitting.</summary>
    internal AppUpdates? Updates => _updates;

    /// <summary>The system's notifications; this platform's unless a test gives others.</summary>
    internal ISystemNotifications? Notifications { get; init; }

    /// <summary>The main window <see cref="Launch"/> composed, shown or not.</summary>
    internal MainWindow? Main => _window;

    /// <summary>The preferences launch composes from, which <c>Program</c> reads first; <c>app.toml</c> in the keypaste home unless a test gives others.</summary>
    internal DesktopPreferences? Preferences { get; init; }

    /// <summary>This process's claim on its user's home, which <c>Program.Run</c> took; none unless it gives one.</summary>
    internal AppClaim? Claim { get; init; }

    /// <summary>The file this start's arguments name, which the first unlock screen offers; none unless <c>Program</c> gives one.</summary>
    internal string? HandedPath { get; init; }

    /// <summary>The <c>keypaste:</c> link this start's arguments name, as Windows and Linux start the app for one; none unless <c>Program</c> gives one.</summary>
    internal HandedLink? HandedLink { get; init; }

    /// <summary>The link held while every vault is locked, which the first unlock acts on.</summary>
    internal HandedLink? HeldLink => _heldLink;

    /// <summary>Only the desktop entry point supplies the system's login item.</summary>
    internal LoginPreference? Login { get; init; }

    /// <summary>The link a terminal finds this app's <c>keypaste</c> through; the platform's own unless a test gives another.</summary>
    internal Func<ICliLink?> CliLinkFor { get; init; } = CliLinks.ForThisProcess;

    /// <summary>The browsers' hosts Settings turns on and off; the user's own unless a test or <c>Program</c> gives others.</summary>
    internal Func<BrowserHostSetup> BrowserHostsFor { get; init; } = BrowserHostSetup.ForThisProcess;

    /// <summary>The handler for <c>keypaste:</c> links that removing keypaste from this computer takes out; Linux's own unless a test gives another.</summary>
    internal Func<XdgLinkHandler?> LinkHandlerFor { get; init; } = XdgLinkHandler.ForThisProcess;

    /// <summary>The applications menu's entry a bare AppImage wrote, which removing keypaste from this computer takes out; Linux's own unless a test gives another.</summary>
    internal Func<XdgMenuEntry?> MenuEntryFor { get; init; } = XdgMenuEntry.ForRemoval;

    /// <summary>What Help › Uninstall keypaste… looks through and removes; this computer's own unless a test gives another, so no test reaches the person's AI tools.</summary>
    internal Func<ComputerRemoval>? RemovalFor { get; init; }

    /// <summary>What removes this copy and keypaste's folder once the app has quit; only <c>Program</c> gives one, so no other start of the app can remove a program.</summary>
    internal Func<InstallRoute, AppRemoval?>? AppRemovalFor { get; init; }

    /// <summary>Whether this start follows an uninstall that could not remove the app, which it says.</summary>
    internal bool NotRemoved { get; init; }

    /// <summary>Whether a quit the system passes on is the person's, such as the Dock's, and not a logout or a shutdown. Only macOS passes on both.</summary>
    internal Func<ShutdownRequestedEventArgs, bool> AskedByPerson { get; init; } = asked => OperatingSystem.IsMacOS() && !MacDock.SystemIsEnding(asked);

    /// <summary>Whether the app sets up each browser keypaste's extension is installed in, at start and every 30 seconds; only <c>Program</c> or a test turns it on, so no other test writes a browser's manifest.</summary>
    internal bool SetsUpBrowsers { get; init; }

    /// <summary>Shows the Dock icon while the main window is open or a vault is unlocked, so ⌘Tab and the Dock reach the app, and hides it while the app is only in the menu bar; set on macOS alone, and by a test.</summary>
    internal Action<bool>? DockIcon { get; init; }

    /// <summary>Hides the whole app so the app used before it comes in front, as macOS's Hide keypaste does; none where the platform has no such call.</summary>
    internal Action? HideApp { get; init; }

    /// <summary>What covers a window's content while it is out of sight, on a Mac, or null where nothing has to.</summary>
    internal Func<IWindowCover>? WindowCover { get; init; }

    /// <summary>Asks the system to show keypaste's icon for a minimized window, or its own picture of it again; a test's records it.</summary>
    internal Action<Window, bool> ShowMinimizedIcon { get; init; } = MinimizedIcon.Show;

    /// <summary>Sends a window behind the app in use, where the platform can; off a Mac, how the search shortcut hands back.</summary>
    internal Action<Window>? SendBehind { get; init; }

    /// <summary>Raises a window in front of the others without the keyboard, where the platform can, for a request waiting on a locked vault.</summary>
    internal Action<Window>? RaiseWithoutFocus { get; init; }

    /// <summary>
    /// Has the system open the running app again, which brings it in front of an app whose password box has the keyboard, and says whether it
    /// was asked; what it is given runs if the system then refuses. Set on macOS alone, and by a test. Only <see cref="ComeForwardForPerson"/>
    /// calls it.
    /// </summary>
    internal Func<Action, bool>? OpenAgain { get; init; }

    /// <summary>Says, once the app runs, what started it; set on macOS alone, and by a test. Elsewhere the login entry's flag says it at once.</summary>
    internal Action<Action<StartedBy>>? FollowStart { get; init; }

    /// <summary>Whether a window has the keyboard, and how the unlock card takes it over another app and gives it back.</summary>
    internal IWindowKeyboard WindowKeyboard { get; init; } = new SystemWindowKeyboard();

    /// <summary>The clock the app measures its waits by, Waiting to unlock and the unlock card's arming among them; a test replaces it.</summary>
    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// The crash reports of the process the app's start runs, whose choice the unlock screen also asks; none for an
    /// app a test or the previewer composes, which then shows neither and leaves an exception on the UI thread to the runtime.
    /// </summary>
    internal CrashReporting? Crashes { get; init; }

    /// <summary>How a window's clipboard is reached; the platform's unless a test or the driver gives another.</summary>
    internal Func<TopLevel, IAppClipboard> Clipboards { get; init; } = window => new AvaloniaClipboard(window);

    /// <summary>The exit code of a run a UI-thread exception ended.</summary>
    internal const int CrashExitCode = 70;

    /// <summary>How a run a UI-thread exception ended stops, given its exit code; the lifetime's own shutdown unless a test, whose shared dispatcher it would end, gives another.</summary>
    internal Action<int>? Ending { get; init; }

    private void QueueLogin(bool atLogin)
    {
        if (NotRemoved || Claim is not { HoldsHome: true } || Login is not { } login)
        {
            return;
        }

        UiThread.PostAfterInput(() =>
        {
            if (_updates?.Route is { } route && RemovalInView is not { IsOpen: true })
            {
                _ = SetUpLoginAsync(login, route, atLogin);
            }
        });
    }

    private async Task SetUpLoginAsync(LoginPreference login, InstallRoute route, bool atLogin)
    {
        _loginNews = await login.StartAsync(route, atLogin, !_preferences!.IsUnread).ConfigureAwait(true);
        (_shell?.Content as SettingsViewModel)?.RefreshLogin();
        TellAboutLogin();
    }

    private void TellAboutLogin()
    {
        if (!_loginNews || _shell is not { } shell || _window is not { IsVisible: true })
        {
            return;
        }

        var news = Keypaste.Desktop.Resources.Strings.OpenAtLoginEnabled;
        _loginNews = false;

        // The first unlock can also choose a vault. A second timed notice would replace the first.
        if (shell.Toasts.Shown.Any(toast => toast.Message == UnlockViewModel.ChosenNotice))
        {
            shell.ShowToast(UnlockViewModel.ChosenNotice, ToastTone.Information, null, news);
        }
        else
        {
            shell.ShowToast(news, ToastTone.Information);
        }
    }

    /// <summary>Whether the arguments start the app for a request that found keypaste closed (S-0008c).</summary>
    /// <param name="args">The process's arguments.</param>
    /// <returns>True when <see cref="InstalledApp.StartFlag"/> is among them.</returns>
    internal static bool StartsForRequest(IEnumerable<string> args) =>
        args.Any(arg => string.Equals(arg, InstalledApp.StartFlag, StringComparison.Ordinal));

    /// <summary>Shows the window from the menu bar or tray.</summary>
    /// <summary>
    /// What the app's check of the browsers did: Settings' browsers are read again, and a browser another program took from
    /// keypaste is said in a notification, which opens Settings › Browser, and in the window, where one found with every vault locked is
    /// said at the next unlock; nothing once the app is disposed.
    /// </summary>
    private void TakeBrowserCheck(Core.Browser.HostCheck check)
    {
        if (_browserWatch is null)
        {
            return;
        }

        if (_shell is { } shell)
        {
            shell.TakeBrowserCheck(check);
        }
        else if (check.TakenOver.Count > 0)
        {
            _browsersUnsaid.Add(check);
        }

        if (check.GaveUp is { } gaveUp)
        {
            Console.Error.WriteLine($"keypaste: setting browsers up waits for the next check: {gaveUp}");
        }

        if (check.TakenOver.Count > 0 && _notifications is { } notifications)
        {
            _browserTaken?.Remove();
            _browserTaken = RaisedNotice.Raise(
                notifications,
                SystemNotice.BrowserTaken,
                () => UiThread.Post(OpenBrowserSettings),
                new PermissionAsk(notifications, () => _vaults?.IsAsking == true || _requested?.Card is { IsVisible: true }, Clock, UiThread.Post));
        }
    }

    private void OpenBrowserSettings()
    {
        OpenWindow();
        _shell?.OpenSettings(SettingsSectionChoice.Browser);
    }

    internal void OpenWindow()
    {
        // The window comes forward for something else now, so an unlock the browser asked for earlier keeps it in front.
        _requested?.KeepWindowInFront();
        BringWindowForward();
    }

    /// <summary>What a card of one vault reaches beside its answers.</summary>
    private CardSettings SettingsFor(OpenVaults vaults, AppVaultSession session, UnansweredRequests requests)
    {
        RequestSettings settings = new(requests, TimeProvider.System, UiThread.Post, OpenWindow, open => _shell?.OpenAgents(session, open));
        return new(
            question => _ = settings.OpenAsync(question),
            question => _ = settings.ConnectAsync(question),
            question => new(NeverProblem(question.Ask.Who)));

        string? NeverProblem(Keypaste.Access.Who who) =>
            vaults.All.FirstOrDefault(vault => ReferenceEquals(vault.Session, session)) is not { } vault ? null
            : (who.Name is { } agent ? vault.Authority.NeverLet(agent) : vault.Authority.NeverLetUnnamed()) is { Changed: false, Reason: var why } ? VaultAgents.Sentence(why) : null;
    }

    private void BringWindowForward()
    {
        if (_window is null || _desktop is null)
        {
            return;
        }

        _desktop.MainWindow ??= _window;
        DockIcon?.Invoke(true);
        _window.Show();

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        _window.Activate();
    }

    /// <summary>
    /// Shows the window at an act of the person's own, such as the menu bar's or tray's Open, and where every vault is locked
    /// asks Windows Hello or Touch ID at once for a vault they can reopen.
    /// </summary>
    internal void OpenWindowAtPersonsAct()
    {
        ComeForwardForPerson();
        OpenWindow();
        WakeUnlock();
    }

    /// <summary>Generate password in the menu bar's or tray's menu: the generator alone, or after the unlock where every vault is locked.</summary>
    private void GenerateAtPersonsAct()
    {
        if (_shell is { } shell && shell.OpenGeneratorCommand.CanExecute(null))
        {
            ComeForwardForPerson();
            shell.OpenGeneratorCommand.Execute(null);
            return;
        }

        _generateOnceOpen = _shell is null ? Clock.GetTimestamp() : null;
        OpenWindowAtPersonsAct();
    }

    private void WakeUnlock()
    {
        _unlock?.Wake();
        AskQuickUnlockAtOnce();
    }

    /// <summary>
    /// Brings keypaste in front of whatever app is in use, a browser with the keyboard in a password box included. Only what the person asked
    /// for may: Open, Generate and Settings in the menu bar's or tray's menu, its Lock and Quit when they ask a question first, the Dock's Open
    /// vault…, the search shortcut, a second start, and a start by a person's or a script's open. A start at login never does, nor a request of
    /// an agent's or a browser's (THREATS.md T-7), which has the unlock card, a prompt, or the window without the keyboard.
    /// </summary>
    /// <remarks>Asked before the window shows, since keys go to the app in use until keypaste is in front and the first showing takes far longer than the switch.</remarks>
    private void ComeForwardForPerson()
    {
        if (OpenAgain is not { } openAgain)
        {
            return;
        }

        // Before the switch, so the Dock icon and the app's menus come with it.
        DockIcon?.Invoke(true);

        if (openAgain(() => UiThread.Post(() => _ownReopens = 0)))
        {
            _ownReopens = _ownReopens > 0 && Clock.GetElapsedTime(_openedAgainAt) < ReopenComesWithin ? _ownReopens + 1 : 1;
            _openedAgainAt = Clock.GetTimestamp();
        }
    }

    /// <summary>Shows the window once macOS says what started the app. Only a person's or a script's open asks for the keyboard.</summary>
    private void ShowAtStart(StartedBy by)
    {
        if (_window is null || _desktop is null)
        {
            return;
        }

        if (by == StartedBy.Open)
        {
            ComeForwardForPerson();
        }

        // A file or a link macOS handed over first has opened the window already.
        if (!_window.IsVisible)
        {
            _desktop.MainWindow = _window;
            DockIcon?.Invoke(true);
            _window.ShowActivated = by == StartedBy.Open;
            _window.Show();
            _window.ShowActivated = true;
        }

        QueueLogin(by == StartedBy.Login);
    }

    /// <summary>How long after <see cref="OpenAgain"/> the system's reopen message is taken as its echo and not as a Dock click.</summary>
    internal static TimeSpan ReopenComesWithin { get; } = TimeSpan.FromSeconds(5);

    /// <summary>Whether a reopen message only answers <see cref="ComeForwardForPerson"/>, whose caller has already opened what the person asked for.</summary>
    private bool TakeOwnReopen()
    {
        if (_ownReopens == 0 || Clock.GetElapsedTime(_openedAgainAt) >= ReopenComesWithin)
        {
            _ownReopens = 0;
            return false;
        }

        _ownReopens--;
        return true;
    }

    /// <summary>
    /// The search shortcut, pressed in any app, and Search… in the menu bar, tray and Dock: an agent's request waiting for an
    /// answer comes forward first, with nothing focused and disarmed for a second (THREATS T-11). Otherwise the window comes forward on
    /// Items with the title bar's search holding the keyboard, its dropdown open; pressed from another app, a copy from it then hands
    /// back. With every vault locked it is the unlock screen; where Windows Hello or Touch ID can reopen a vault the search follows the unlock
    /// the press asked for, if it opens within <see cref="SearchWaitsForUnlock"/> and nothing locked meanwhile, and never a later one.
    /// </summary>
    internal void SearchAtPersonsAct()
    {
        // Read before keypaste comes forward: whether the person was in keypaste, and whether the window was showing, which a hand back restores.
        var fromKeypaste = _desktop?.Windows.Any(window => window is { IsVisible: true, IsActive: true }) == true;
        _windowWasShown = _window?.IsVisible == true && _window.WindowState != WindowState.Minimized;

        ComeForwardForPerson();

        if (_vaults?.ShowPrompt() == true)
        {
            return;
        }

        if (_requested?.Card is { IsVisible: true } card)
        {
            card.BringForward();
            return;
        }

        OpenWindow();
        _unlock?.Wake();

        if (_shell is null)
        {
            if (_unlock is { AsksQuickUnlockAtOnce: true } unlock)
            {
                _ = SearchAfterQuickUnlockAsync(unlock, handsBack: !fromKeypaste);
            }
        }
        else
        {
            _commands?.StartSearch(handsBack: !fromKeypaste);
        }
    }

    /// <summary>How long the search shortcut's search waits for the quick unlock it asked for: past it, a vault opening shows the window as any unlock does.</summary>
    internal static TimeSpan SearchWaitsForUnlock { get; } = TimeSpan.FromMinutes(2);

    /// <summary>Asks Windows Hello or Touch ID for the vault the unlock screen offers, then searches if that unlock opened it in time with no lock between.</summary>
    private async Task SearchAfterQuickUnlockAsync(UnlockViewModel unlock, bool handsBack)
    {
        var asked = Clock.GetUtcNow();
        var locks = _locks;
        await unlock.ResumeAsync().ConfigureAwait(true);

        if (_shell is not null && locks == _locks && Clock.GetUtcNow() - asked <= SearchWaitsForUnlock)
        {
            _commands?.StartSearch(handsBack);
        }
    }

    /// <summary>
    /// After a copy from the search the shortcut opened: keypaste goes back where it was, so the app the person was in is in front. A Mac
    /// hides the app as Hide keypaste does; elsewhere a window that was hidden is hidden again and one that was open is sent behind
    /// the app in use, never minimized, so it stays where the person left it. An agent's prompt waiting beside it keeps keypaste in front.
    /// </summary>
    private void HandBackFromSearch()
    {
        if (_vaults?.IsAsking == true || _window is null)
        {
            return;
        }

        if (HideApp is { } hide)
        {
            hide();
        }
        else if (!_windowWasShown)
        {
            _window.Hide();
        }
        else
        {
            SendBehind?.Invoke(_window);
        }
    }

    private void AskQuickUnlockAtOnce()
    {
        if (_shell is null)
        {
            _unlock?.AskQuickUnlockAtOnce();
        }
    }

    /// <summary>
    /// Closes the window into the menu bar or tray. Unlocked vaults stay unlocked, answering agents, until the idle lock,
    /// a lock the person makes, <c>keypaste lock</c> or quitting; with none unlocked the unlock screen starts over.
    /// </summary>
    internal void CloseToTray()
    {
        if (_session is null || _window is null)
        {
            return;
        }

        _requested?.WindowClosed();
        _generateOnceOpen = null;

        var unlocked = _vaults?.Unlocked.Count > 0;

        if (!unlocked)
        {
            // Locking stops a hardware key waiting for its touch, so an unlock under way cannot finish with a later touch.
            _ = _session.LockAsync(VaultLockReason.Closed);
            _ = _vaults?.LockAllAsync(VaultLockReason.Closed);

            // A password typed on the unlock screen is dropped with it, and an unlock it started locks again as it finishes.
            ShowUnlock(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));
        }

        _window.Hide();

        if (!unlocked)
        {
            DockIcon?.Invoke(false);
        }
    }

    /// <summary>
    /// Puts the browser that brought keypaste forward back in front, so the person can pick there: on a Mac keypaste hides as
    /// Hide keypaste does, elsewhere the window goes into the tray as closing it does. Vaults stay unlocked. With no tray on
    /// Windows or Linux the window stays, since nothing would bring it back, and so does one an agent's prompt waits beside.
    /// </summary>
    internal void HandBackToBrowser()
    {
        if (_window is null || _vaults?.IsAsking == true)
        {
            return;
        }

        if (HideApp is { } hide)
        {
            hide();
        }
        else if (_preferences?.StaysInTray == true)
        {
            _window.Hide();
        }
    }

    internal void OnActivated(object? sender, ActivatedEventArgs e)
    {
        if (e.Kind == ActivationKind.Reopen)
        {
            // A Dock click, or another program's open: macOS is bringing the app forward itself.
            if (!TakeOwnReopen())
            {
                OpenWindow();
                WakeUnlock();
            }
        }
        else if (e is FileActivatedEventArgs { Files: [var file, ..] } && file.TryGetLocalPath() is { } path)
        {
            OpenWindow();
            TakeHanded(path);
        }
        else if (e is ProtocolActivatedEventArgs { Uri: { } uri } && HandedLink.TryParse(uri.OriginalString, out var link))
        {
            TakeLink(link);
        }
    }

    /// <summary>
    /// A <c>keypaste:</c> link the system or a second start handed the app: acted on in the window, or held while every vault
    /// is locked and acted on once one unlocks, since a share is added to a vault and the sign-in sheets live there too.
    /// Only the newest link is held.
    /// </summary>
    internal void TakeLink(HandedLink link)
    {
        ArgumentNullException.ThrowIfNull(link);

        OpenWindow();

        if (_shell is { } shell)
        {
            shell.TakeLink(link);
        }
        else
        {
            _heldLink = link;
            _unlock?.SayLinkWaits(link.Kind);
        }
    }

    /// <summary>
    /// A file the system or a second start named: selected on the unlock screen, or with a vault open offered behind
    /// a question, since only the person's answer may lock that vault, and any draft in it goes through the discard ask.
    /// </summary>
    internal void TakeHanded(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (_shell is { } shell)
        {
            shell.AskOpenHanded(path, () => LockThen(unlock => unlock.TakeHanded(path)));
        }
        else
        {
            _unlock?.TakeHanded(path);
        }
    }

    private void NoteUntouchedLayout(object? sender, EventArgs e)
    {
        _window!.Opened -= NoteUntouchedLayout;
        _untouchedLayout = _window.Layout(false);
    }

    /// <summary>Keeps how the window stands in <c>app.toml</c>, on close, lock and quit; with no shell, what the last one left. A window nobody has touched since its first opening has nothing to keep, so the file stays as it was.</summary>
    private void KeepWindowLayout()
    {
        if (_crashed || _window is null || _preferences is null)
        {
            return;
        }

        var kept = _preferences.Current;

        var tables = _shell?.Tables;

        if (_window.Layout(_shell?.SidebarHidden ?? kept.SidebarHidden, tables is null ? kept.TableSorts : tables.SortsText) is { } layout
            && (kept.Window is not null || layout != _untouchedLayout))
        {
            _preferences.KeepWindow(layout);
        }
    }

    private void OnMainWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        // A person whose window has closed before had a layout kept, so an earlier version's behaviour is theirs to keep.
        var closedBefore = _preferences?.Current.Window is not null;
        KeepWindowLayout();

        if (_quitting || e.CloseReason != WindowCloseReason.WindowClosing)
        {
            return;
        }

        // The first close asks what closing does, where a menu bar or tray can hold keypaste; without one, closing quits and nothing is asked.
        if (_preferences is { Current.CloseAsked: false } asking && TrayHostsIcons && _window is { } window)
        {
            e.Cancel = true;

            if (!window.AsksFirstClose)
            {
                var keep = asking.Current.StayInTray ?? (!closedBefore || asking.StaysInTray);
                window.AskFirstClose(keep, AnsweredFirstClose);
            }

            return;
        }

        // Closing the window quits unless the app stays in the tray, so it asks about a received share, a new item and an edit as Quit does.
        if (_preferences?.StaysInTray != true)
        {
            // Once this close has ended, since finishing the uninstall closes the window itself.
            if (RemovalInView is { FinishesAtQuit: true })
            {
                e.Cancel = true;
                UiThread.Post(Quit);
                return;
            }

            e.Cancel = AskedBeforeQuitting(QuitNow);
            return;
        }

        e.Cancel = true;
        CloseToTray();
    }

    /// <summary>Whether the desktop shows keypaste's icon in a menu bar or tray; on Linux only once a StatusNotifierWatcher answered, asked at launch.</summary>
    /// <remarks>A value set here stands: the launch's probe answers only where none was given.</remarks>
    internal bool TrayHostsIcons
    {
        get => _trayHostsIcons;
        set
        {
            _trayHostsIcons = value;
            _trayHostsIconsGiven = true;
        }
    }

    private bool _trayHostsIcons = !OperatingSystem.IsLinux();
    private bool _trayHostsIconsGiven;

    private async Task AskWhetherTrayHostsIconsAsync()
    {
        var hosts = await SystemTray.HostsIconsAsync(Tmds.DBus.Protocol.DBusAddress.Session).ConfigureAwait(false);
        UiThread.Post(() =>
        {
            if (!_trayHostsIconsGiven)
            {
                _trayHostsIcons = hosts;
            }
        });
    }

    /// <summary>The first-close sheet's Done: the choice kept, the icon shown or hidden for it, and the window closed as chosen.</summary>
    private void AnsweredFirstClose(bool keepRunning)
    {
        if (_preferences is not { } preferences)
        {
            return;
        }

        preferences.Record(settings => settings with { StayInTray = keepRunning, CloseAsked = true });
        _tray?.Show(keepRunning);
        _window?.Close();
    }

    private AppCommands Commands(MainWindow window, AppVaultSession session, string? home)
    {
        var mac = OperatingSystem.IsMacOS();

        return new AppCommands(new AppCommandHost
        {
            Session = session,
            Vaults = _vaults,
            Shell = () => _shell,
            Unlock = () => _unlock,
            Window = () => _window,
            Focused = mac ? null : () => window.EditTarget,
            Home = home,
            About = ShowAbout,
            Quit = Quit,
            OpenAnother = OpenAnother,
            OpenWindow = OpenWindow,
            IsInGenerator = () => _generatorWindows?.IsInFront == true,
            ComeForward = ComeForwardForPerson,
            ShowPrompt = () => _vaults?.ShowPrompt() == true,
            OpenWeb = OpenWeb,
            Hide = mac ? MacDock.Hide : null,
            HideOthers = mac ? MacDock.HideOthers : null,
            ShowAll = mac ? MacDock.ShowAll : null,
            Search = SearchAtPersonsAct,
            Updates = _updates,
        });
    }

    /// <summary>About keypaste: Settings › About, or with every vault locked the licences, so the copyright and warranty notice is always a menu away.</summary>
    private void ShowAbout()
    {
        OpenWindow();

        if (_shell is { } shell)
        {
            shell.OpenSettings(SettingsSectionChoice.About);
        }
        else if (_window is { OwnedWindows.Count: 0 } window)
        {
            _licences.Open(window.EditTarget as Control ?? window, LegalText.Licences);
        }
    }

    private void OpenWeb(Uri address)
    {
        if (_window is null)
        {
            return;
        }

#pragma warning disable RS0030 // Help's own pages, which the person asked to open from the Help menu.
        _ = WebLaunchers(_window).OpenAsync(address);
#pragma warning restore RS0030
    }

    /// <summary>File › Open vault… or Open recent with a vault open: locks it, then picks or offers the file on the unlock screen.</summary>
    private void OpenAnother(string? path)
    {
        LockThen(path is null ? unlock => unlock.BrowseCommand.Press() : unlock => _ = unlock.Offer(path));
    }

    // Changes not saved in a project are answered about before the lock that another file needs.
    private void LockThen(Action<UnlockViewModel> then)
    {
        if (_shell?.AsksBeforeDroppingTable(Lock, leave: ShellViewModel.TableLeave.Lock) != true)
        {
            Lock();
        }

        void Lock()
        {
            _afterLock = then;
            _ = _vaults?.LockAllAsync(VaultLockReason.Manual);
        }
    }

    /// <summary>
    /// Quit, from a menu, the tray or the Dock: a received share that will not open again, or a new item or an edit not saved, is asked about
    /// first, in the window. While Uninstall keypaste… says keypaste goes once the person quits, this is its own Quit keypaste.
    /// </summary>
    private void Quit()
    {
        if (RemovalInView is { FinishesAtQuit: true } removal)
        {
            removal.QuitCommand.Press();

            // The tray's Quit can find the window hidden, and an app that could not be removed says so there.
            if (removal.IsUnfinished)
            {
                ComeForwardForPerson();
                OpenWindow();
            }

            return;
        }

        if (AskedBeforeQuitting(QuitNow))
        {
            ComeForwardForPerson();
            return;
        }

        QuitNow();
    }

    /// <summary>Update now: what finishes the update starts once quitting is certain, so a quit the person cancels leaves no update waiting on it.</summary>
    private void QuitIntoUpdate(UpdateInstall install)
    {
        // An update would put back the copy the person is removing.
        if (RemovalInView is { FinishesAtQuit: true })
        {
            _updates?.StayedOpen();
            Quit();
            return;
        }

        void Go()
        {
            _updates?.FinishAndReopen(install, Environment.ProcessId);
            QuitNow();
        }

        if (!AskedBeforeQuitting(Go, () => _updates?.StayedOpen()))
        {
            Go();
        }
    }

    // The unlock screen a shell replaced is still held, and its removal went with the shell.
    private ComputerRemovalViewModel? RemovalInView => _shell is { } shell ? shell.Removal : _unlock?.Removal;

    private ComputerRemovalViewModel? HandOverRemoval() => _shell is { } shell ? shell.HandOverRemoval() : _unlock?.HandOverRemoval();

    private ComputerRemovalViewModel Removal()
    {
        var home = KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));

        var route = _updates?.Route ?? new InstallRoute(InstalledBy.Unknown, null, null);
        var app = AppRemovalFor?.Invoke(route);
        ComputerRemovalViewModel? removal = null;
        removal = new ComputerRemovalViewModel(
            RemovalFor ?? RemovalFromThisComputer,
            home,
            route,
            TimeProvider.System,
            StopSettingUpBrowsers,
            StartSettingUpBrowsers,
            QuitAfterRemoval,
            KnownVaults(home))
        {
            App = app,
            LoginReady = Login?.Work ?? Task.CompletedTask,
            SignInStaysOnServer = () => _preferences!.Internet.IsOffline && new AccountStore(home).Read() is not null,
            QuitThenRemove = stayed => QuitThenRemove(app, () => removal!.Taken(HomeContents.Read(home)), () => SignOutAsync(home), stayed, () => removal!.ShowAppStayed()),
        };

        return removal;
    }

    private async Task SignOutAsync(string home)
    {
        var signIn = ShellViewModel.AccountSignInOver(ShellViewModel.ServiceTransportOver(_preferences!.Internet, ShareTransport), home, TimeProvider.System);
        await signIn.EndForRemovalAsync(signIn.Current).ConfigureAwait(true);
    }

    /// <summary>
    /// The removal starts once quitting is certain, so a quit the person cancels leaves none waiting on it, and the sign-in ends once it has
    /// started, so one that can't start leaves the person signed in. With nothing to remove the app, it only signs out and quits.
    /// </summary>
    private void QuitThenRemove(AppRemoval? app, Func<HomeContents> taken, Func<Task> signOut, Action stayed, Action failed)
    {
        async void Go()
        {
            try
            {
                app?.Start(Environment.ProcessId, taken(), TimeProvider.System.GetUtcNow());
            }
            catch (System.ComponentModel.Win32Exception)
            {
                failed();
                return;
            }

            _quitAfterRemoval = true;
            await signOut().ConfigureAwait(true);
            QuitNow();
        }

        if (!AskedBeforeQuitting(Go, stayed))
        {
            Go();
        }
    }

    // The vaults this computer opened before and the one open now, which a cleared list leaves out.
    private List<string> KnownVaults(string home)
    {
        List<string> known = [.. RecentVaults.Load(KeypasteHome.RecentPath(home)).Select(vault => vault.Path)];

        if (_session?.VaultPath is { } open && !known.Exists(path => string.Equals(path, open, PathIdentity.Comparison)))
        {
            known.Add(open);
        }

        return known;
    }

    // Installing a ready update at this quit would put back the copy the person is removing.
    private void QuitAfterRemoval()
    {
        _quitAfterRemoval = true;
        Quit();
    }

    private ComputerRemoval RemovalFromThisComputer()
    {
        var tools = ClientConnector.ForThisProcess();
        var (browsers, unreadable) = BrowserHostsFor().Hosts is { } hosts ? (hosts, null) : BrowserHostSetup.ForRemoval();

        return new ComputerRemoval(tools.Machine.ForARemoval(), tools.Runner)
        {
            Browsers = browsers,
            BrowsersUnreadable = unreadable,
            TerminalLink = CliLinkFor(),
            Login = Login?.Item,
            LinkHandler = LinkHandlerFor(),
            MenuEntry = MenuEntryFor(),
            TouchIdKeys = OperatingSystem.IsMacOS() ? TouchIdKeys.ForThisMac(Unexpected) : null,
            WindowsHelloKey = WindowsHelloKeys.ForThisProcess(),
        };
    }

    // The app checks the browsers every 30 seconds, setting up each one keypaste's extension is installed in.
    private void StartSettingUpBrowsers()
    {
        if (_browserWatch is null && SetsUpBrowsers && Claim is not null && BrowserHostsFor().Hosts is { } hosts)
        {
            _browserWatch = new BrowserHostWatch(hosts, Clock, UiThread.Post);
            _browserWatch.Checked += TakeBrowserCheck;
            _browserWatch.Start();
        }
    }

    // Its next check would set each browser up again in the moments before the app quits.
    private void StopSettingUpBrowsers()
    {
        if (_browserWatch is { } watch)
        {
            watch.Checked -= TakeBrowserCheck;
            watch.Dispose();
            _browserWatch = null;
        }
    }

    private void QuitNow()
    {
        _quitting = true;
        _quitByPerson = true;
        StopAnswering();
        _ = _desktop?.TryShutdown();
    }

    /// <summary>The tray's Lock: as Quit asks first, with the window shown so the question can be seen.</summary>
    private void LockAtPersonsAct()
    {
        void Lock() => _ = _vaults?.LockAllAsync(VaultLockReason.Manual);
        if (_shell is not { } shell)
        {
            Lock();
        }
        else if (shell.LockAtPersonsAct(Lock))
        {
            OpenWindow();
            ComeForwardForPerson();
        }
    }

    // The question is in the receive sheet, so the window comes forward to show it.
    private bool AskedBeforeDroppingShare(ShareLeave leave, Action then, Action? stayed = null)
    {
        if (_shell?.AsksBeforeDroppingShare(leave, then, stayed) != true)
        {
            return false;
        }

        OpenWindow();
        return true;
    }

    // A share first, whose question ends in leaving; a form typed in the window behind it is then asked about in turn.
    private bool AskedBeforeQuitting(Action then, Action? stayed = null, bool waits = true, bool saving = false)
    {
        return (waits && WaitsForSave(then, stayed)) || AskedBeforeDroppingShare(ShareLeave.Quit, () => AskThenQuit(then, Stay, saving), Stay) || AskedBeforeDroppingForm(then, Stay, saving);

        void Stay()
        {
            _copies.ForEach(copy => copy.EndQuit());
            stayed?.Invoke();
        }
    }

    // Whether a quit already waits for a form's save, so a second one adds nothing.
    private bool _waitsForSave;

    /// <summary>Has the person's quit wait, no longer than for the clipboard, for a form's or a project's save, and then ask about whatever it would lose, the form of a save that failed or still waits among it.</summary>
    private bool WaitsForSave(Action then, Action? stayed)
    {
        if (_shell?.SavesUnderWay is not { } saving)
        {
            return false;
        }

        if (_waitsForSave)
        {
            stayed?.Invoke();
        }
        else
        {
            _waitsForSave = true;
            // Given back meanwhile, so the two waits are never added up.
            _copies.ForEach(copy => copy.BeginQuit());
            _ = AskAfterAsync();
        }

        return true;

        async Task AskAfterAsync()
        {
            await WaitForAsync(saving).ConfigureAwait(true);
            _waitsForSave = false;

            // A logout may have come meanwhile, which asks none of this.
            if (!_quitting && !_shuttingDown && !AskedBeforeQuitting(then, stayed, waits: false, saving: true))
            {
                then();
            }
        }
    }

    // A quit and a logout wait for saves no longer than for the clipboard, counted from the first of them.
    private async Task WaitForAsync(Task saves) =>
        await saves.WaitAsync(_copies.Select(copy => copy.QuitLeft).Append(ClipboardCountdown.QuitWaits).Min(), Clock).ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);

    private void AskThenQuit(Action then, Action? stayed, bool saving)
    {
        if (!AskedBeforeDroppingForm(then, stayed, saving))
        {
            then();
        }
    }

    private bool AskedBeforeDroppingForm(Action then, Action? stayed, bool saving)
    {
        if (_shell?.AsksBeforeDroppingForm(then, stayed, saving) != true)
        {
            return false;
        }

        OpenWindow();
        return true;
    }

    // A quitting app no longer tells a second start it showed its window, so that start waits to take the home instead, and no longer hears an agent find it locked.
    private void StopAnswering()
    {
        _reopen?.Dispose();
        _reopen = null;
        _waitingList?.Dispose();
        _waitingLog?.Dispose();
        _waitingList = null;
    }

    private void OnPreferencesChanged(object? sender, EventArgs e)
    {
        if (_preferences is { } preferences)
        {
            _tray?.Show(preferences.StaysInTray);
            _window?.AskForVibrancy(preferences.ReduceTransparency);
            Mask.HideRevealedAfter = preferences.HidesRevealedAfter;
        }
    }

    /// <summary>How the app asks for a file; the platform's picker unless a test gives another.</summary>
    internal Func<TopLevel, IVaultFilePicker> Pickers { get; init; } = window => new StorageProviderPicker(window);

    /// <summary>KeePassXC's local settings files, whose databases the first run offers; read each time the welcome shows. This computer's when <c>Program</c> starts the app, none unless a test gives them, so no test reads the person's own.</summary>
    internal Func<IReadOnlyList<string>> KeePassXcConfigs { get; init; } = static () => [];

    /// <summary>How an item's web address reaches the browser; the platform's launcher unless a test gives another.</summary>
    internal Func<TopLevel, IWebLauncher> WebLaunchers { get; init; } = window => new PlatformWebLauncher(window);

    /// <summary>How share links reach their server; the shell makes one unless a test gives another.</summary>
    internal HttpMessageHandler? ShareTransport { get; init; }

    /// <summary>
    /// Turns the saved preferences into behaviour: the palette the app paints in and the timeout
    /// its session locks on.
    /// </summary>
    /// <param name="preferences">The preferences this process was composed from.</param>
    /// <param name="clock">The clock the session measures idleness against.</param>
    /// <returns>A session armed for <paramref name="preferences"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="preferences"/> is null.</exception>
    /// <remarks>
    /// <para>
    /// <b>The theme is applied before the window is built</b>, so the first frame is painted in the
    /// saved palette rather than flashing the default one on the way to it.
    /// </para>
    /// <para>
    /// <c>internal</c> so a test can run exactly what launch runs. Starting a second Avalonia
    /// application to check this is not available — the test assembly's headless session is one per
    /// process and says why — so the seam is this method rather than the process.
    /// </para>
    /// </remarks>
    internal AppVaultSession Compose(DesktopPreferences preferences, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        return NewSession(preferences, clock);
    }

    /// <summary>A locked session for one vault, with its own claim, idle timer and quick unlock copies, armed for <paramref name="preferences"/>.</summary>
    /// <param name="preferences">The preferences this process was composed from.</param>
    /// <param name="clock">The clock the session measures idleness against.</param>
    internal AppVaultSession NewSession(DesktopPreferences preferences, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(preferences);

        var home = KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));

        return new AppVaultSession(
            KeyDerivation,
            clock,
            preferences.IdleTimeout,
            home,
            HardwareKeys(),
            QuickUnlockKeys is { } keys ? keys() : MachineKeys(home))
        {
            Internet = preferences.Internet,
            Unexpected = Unexpected,
        };
    }

    // One for the process, since Touch ID deletes what an earlier run under this home left when it is made.
    private IQuickUnlockKeys? MachineKeys(string home)
    {
        if (!_quickUnlockComposed)
        {
            _quickUnlockKeys = MachineQuickUnlock.Keys(home, Unexpected);
            _quickUnlockComposed = true;
        }

        return _quickUnlockKeys;
    }

    /// <summary>What reaches hardware keys; the connected YubiKeys unless a test gives another.</summary>
    internal Func<IChallengeResponseDevice> HardwareKeys { get; init; } = () => new YubiKeyHardware();

    /// <summary>What a quick unlock asks; Windows Hello in the Windows build on Windows, Touch ID on macOS and none elsewhere, unless a test gives another.</summary>
    internal Func<IQuickUnlockKeys?>? QuickUnlockKeys { get; init; }

    /// <summary>What its sessions create vaults with and call a vault weak against.</summary>
    internal KeyDerivationPolicy KeyDerivation { get; init; } = KeyDerivationPolicy.Production;

    /// <summary>Keeps a report of an exception a catch-everything block caught, when crash reports are composed and on.</summary>
    /// <param name="exception">The exception.</param>
    /// <param name="site">The block, one of <see cref="CrashReporting"/>'s site names.</param>
    internal void Unexpected(Exception exception, string site) => Crashes?.Unexpected(exception, site);

    /// <summary>Arms Lock on sleep and Lock when the screen locks against <paramref name="system"/>.</summary>
    /// <param name="system">What says the computer sleeps or its screen locked.</param>
    /// <param name="preferences">Where both settings are read, at each signal.</param>
    /// <param name="lockNow">What a lock for that reason is, complete once nothing of a vault is left.</param>
    /// <returns>The watch, which owns <paramref name="system"/> from here.</returns>
    internal static AwayLock WatchAway(ISystemAway system, DesktopPreferences preferences, Func<VaultLockReason, Task> lockNow)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(lockNow);

        return new AwayLock(system, () => LockIf(preferences.LocksOnSleep, VaultLockReason.Slept), () => _ = LockIf(preferences.LocksWithScreen, VaultLockReason.ScreenLocked));

        Task LockIf(bool on, VaultLockReason reason) => on ? lockNow(reason) : Task.CompletedTask;
    }

    /// <summary>
    /// Locks every vault as the computer sleeps or its screen locks, off the UI thread, so the clipboard and the window are given back
    /// meanwhile whatever a vault still has to save.
    /// </summary>
    /// <returns>Completes once the copied value, each open vault's key and the vault on screen are gone; an unlock under way is not waited for.</returns>
    private async Task LockWhileAwayAsync(VaultLockReason reason)
    {
        // The unlock screen can hold a checked backup's password one click from an open vault, so that goes too.
        _unlock?.CancelPendingRestore();

        var clipboard = _shell?.Clipboard;
        var locking = _vaults?.LockEachAsync(reason) ?? Task.CompletedTask;

        if (clipboard is not null)
        {
            await UiThread.InvokeAsync(clipboard.ClearNowAsync, DispatcherPriority.Send).ConfigureAwait(false);
        }

        await locking.ConfigureAwait(false);

        // After what the locks queued for the window, and the layout it asked for.
        await UiThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Arms idle-activity tracking against a window.
    /// </summary>
    /// <param name="window">The window a person uses.</param>
    /// <param name="session">What activity keeps open: launch gives every open vault.</param>
    /// <param name="clock">The clock the pointer throttle measures against.</param>
    /// <param name="onActivity">What else a keystroke, click, wheel turn or counted pointer move does.</param>
    /// <returns>The watch, which the application owns for its lifetime.</returns>
    /// <remarks><c>internal</c> for the reason <see cref="Compose"/> is: a test runs what launch runs.</remarks>
    internal static ActivityWatch Observe(
        Window window,
        IIdleWatched session,
        TimeProvider clock,
        Action onActivity) =>
        new(window, session, clock, onActivity);

    /// <summary>
    /// Binds the keyboard chords to a window.
    /// </summary>
    /// <param name="window">The window a person types into.</param>
    /// <param name="session">The session <c>Ctrl/Cmd+L</c> locks.</param>
    /// <param name="unlock">The unlock screen, while it is showing.</param>
    /// <param name="shell">The unlocked shell, while it is showing.</param>
    /// <param name="isInGenerator">Whether the generator's window has the keyboard.</param>
    /// <returns>The binding, which the application owns for its lifetime.</returns>
    /// <remarks><c>internal</c> for the reason <see cref="Compose"/> is: a test runs what launch runs.</remarks>
    internal static Shortcuts Bind(
        Window window,
        AppVaultSession session,
        Func<UnlockViewModel?> unlock,
        Func<ShellViewModel?> shell,
        Func<bool>? isInGenerator = null) =>
        new(window, session, unlock, shell, isInGenerator);

    /// <summary>
    /// Takes a secret back off the clipboard before the process goes away.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Cancels the shutdown once, clears, then shuts down for real. Without this a quit two seconds
    /// after a copy leaves the password on the clipboard with nothing left running to clear it, and
    /// quitting is the most ordinary thing anybody does with an app.
    /// </para>
    /// <para>
    /// This hook runs only on orderly shutdown because a terminated process cannot clear the clipboard.
    /// </para>
    /// </remarks>
    private void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        // The quit already under way ends the app once the clipboard is given back, which takes seconds at most.
        if (_clearingCopies)
        {
            e.Cancel = true;
            return;
        }

        // The Dock's Quit finishes an uninstall that waits for it, as Quit does; a logout or a shutdown never does.
        if (!_quitting && !_shuttingDown && RemovalInView is { FinishesAtQuit: true } && AskedByPerson(e))
        {
            e.Cancel = true;
            UiThread.Post(Quit);
            return;
        }

        // A quit the system asked for, such as the Dock's, asks about a received share, a new item and an edit as Quit does; the person's Quit already asked.
        if (!_quitting && !_shuttingDown && AskedBeforeQuitting(QuitNow, waits: AskedByPerson(e)))
        {
            // A logout or a restart, which nobody may be there for, only opens the window.
            if (AskedByPerson(e))
            {
                ComeForwardForPerson();
            }

            e.Cancel = true;
            return;
        }

        StopAnswering();
        KeepWindowLayout();

        // The person's own quit, now certain, installs a ready update when Settings' switches and its 48 hours allow, and the app
        // stays closed; a logout or a system shutdown never does, since the system may end the install before it is done.
        if (_quitByPerson && !_quitAfterRemoval)
        {
            _updates?.InstallAtQuit(Environment.ProcessId);
        }

        if (_shuttingDown || (_shell is null && !_copies.Exists(copy => copy.IsUnfinished) && Login?.Work.IsCompleted != false))
        {
            Dispose();

            // A second request while the quit below is stopping the endpoint ends the process only once it has stopped.
            _ending?.Wait();
            return;
        }

        // The person's quit has waited for these already, or was told to leave them.
        var saves = _quitting ? null : _shell?.SavesUnderWay;
        _shuttingDown = true;
        _clearingCopies = true;
        _generators?.Close();
        e.Cancel = true;

        _ = UiThread.InvokeAsync(async () =>
        {
            await Task.WhenAll(GiveBackClipboardAsync(), WaitForAsync(saves ?? Task.CompletedTask)).ConfigureAwait(true);
            _clearingCopies = false;
            await QuitAsync().ConfigureAwait(true);

            // A slow login item must not keep a vault open while the app quits.
            if (Login is { } login)
            {
                await login.Work.ConfigureAwait(true);
            }

            _desktop?.Shutdown();
        });
    }

    // A shell that locked may still be trying to clear what it copied.
    private Task GiveBackClipboardAsync() => Task.WhenAll(_copies.Select(copy => copy.CloseAsync()));

    /// <summary>
    /// Hides the window, so nothing reaches the screens it disposes, drops what <see cref="Dispose"/> drops, then waits
    /// for the authority to end on a thread of its own, so the app keeps responding while the endpoint stops.
    /// </summary>
    private async Task QuitAsync()
    {
        var vaults = _vaults;
        _vaults = null;
        _authority = null;

        if (_window is { IsVisible: true } window)
        {
            window.Hide();
        }

        Dispose();

        if (vaults is not null)
        {
            _ending = vaults.QuitAsync();
            await _ending.ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Any open vault locked: with another still open the window keeps them all, built again on an open one when the one
    /// it was built on locked, with that vault's unlock form in view; once none is open, the unlock screen.
    /// </summary>
    private void OnLocked(object? sender, VaultLockReason reason)
    {
        _locks++;

        UiThread.Post(() =>
        {
            // An app ending after a crash builds no screen it is about to take down.
            if (_crashed || _vaults is not { } vaults)
            {
                return;
            }

            _tray?.Refresh();
            _shell?.SiteIcons?.Forget();
            _generators?.Close();

            // A card left up to say its request expired goes with the lock, as the requests still asking did.
            vaults.Turns.DismissHeld();
            _saves?.Lock();

            // The Dock icon stays only while the window shows or a vault is unlocked.
            if (vaults.Unlocked.Count == 0 && _window is { IsVisible: false })
            {
                DockIcon?.Invoke(false);
            }

            if (_shell is { } shell && vaults.Unlocked is [var open, ..])
            {
                if (ReferenceEquals(sender, shell.Anchor))
                {
                    var handed = shell.HandOver();
                    shell.RememberDroppedEdit();
                    var copies = shell.Toasts.SavedCopies;
                    KeepWindowLayout();
                    ShowShell(open, LockMessage(reason));

                    _shell?.TakeOver(handed);

                    if (!handed.IsShown)
                    {
                        _shell?.ShowVaultOf(shell.Anchor);
                    }

                    foreach (var copy in copies)
                    {
                        if (vaults.Unlocked.Any(vault => vault.Session.Identity?.Key == copy.VaultKey))
                        {
                            _shell?.Toasts.SavedCopy(copy.Message, copy.VaultKey);
                        }
                    }
                }
                else
                {
                    shell.CountWhenAVaultChanged();
                }

                return;
            }

            // Every vault locking together tells this once per vault; the first to arrive shows the unlock screen.
            if (_shell is null && (_lockedAll || !ReferenceEquals(sender, _session)))
            {
                return;
            }

            _lockedAll = _shell is not null;
            KeepWindowLayout();
            ShowUnlock(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable), LockMessage(reason), reason);
        });

        // After every screen has answered the lock.
        UiThread.PostAfterInput(() =>
        {
            _window?.LetGoOfWhatLeft();
            _pictures?.VaultLocked();
        });
    }

    private void OnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        EndAfterCrash(e.Exception);
    }

    /// <summary>
    /// What an exception nothing on the UI thread caught does: its report is kept while reports are on, then the
    /// vault locks, the clipboard is given back and the app quits with <see cref="CrashExitCode"/>, so neither a copied
    /// secret nor the exception's message, which the runtime would print, outlives it.
    /// </summary>
    /// <remarks><c>internal</c> so a test runs it as the dispatcher's hook does; a second exception while it ends is only reported.</remarks>
    internal void EndAfterCrash(Exception exception)
    {
        Crashes?.Crash(exception);

        if (_crashed)
        {
            return;
        }

        _crashed = true;
        _quitting = true;
        StopAnswering();

        var session = _session;
        var desktop = _desktop ?? ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;

        UiThread.Post(async () =>
        {
            try
            {
                if (session is not null)
                {
                    await session.LockAsync(VaultLockReason.Shutdown).ConfigureAwait(true);
                }

                await GiveBackClipboardAsync().ConfigureAwait(true);
                await QuitAsync().ConfigureAwait(true);
            }
            finally
            {
                if (Ending is { } ending)
                {
                    ending(CrashExitCode);
                }
                else
                {
                    desktop?.Shutdown(CrashExitCode);
                }
            }
        });
    }

    /// <summary>What the unlock screen says after a lock for <paramref name="reason"/>, or null where its lock note is enough.</summary>
    internal static string? LockMessage(VaultLockReason reason) => reason switch
    {
        VaultLockReason.AccessChanged => AccessChangedMessage,
        VaultLockReason.ReloadRefused => ReloadRefusedMessage,
        _ => null,
    };

    /// <summary>Keeps an imported file in place: locks the open vault and puts that file on the unlock screen.</summary>
    private void OpenInPlace(string path, string? keyfile, int? hardwareKeySlot)
    {
        if (_shell?.AsksBeforeDroppingTable(Lock, leave: ShellViewModel.TableLeave.Lock) != true)
        {
            Lock();
        }

        void Lock()
        {
            _openNext = (path, keyfile, hardwareKeySlot);
            _ = _vaults?.LockAllAsync(VaultLockReason.Manual);
        }
    }

    /// <summary>What the unlock screen says when an access change could not carry on with the vault open.</summary>
    internal const string AccessChangedMessage =
        "The vault's password or key file was changed, and it locked rather than open again. Unlock it with the new ones.";

    /// <summary>What the unlock screen says when a reload found that another program changed what unlocks the vault.</summary>
    internal const string ReloadRefusedMessage =
        "Another program changed this vault's password or key file, so it locked instead of reloading. Unlock it with the new ones.";

    // Each notice waits for the unlock of the vault that lost the change.
    private readonly List<DroppedEdit> _droppedEdits = [];

    /// <summary>Keeps a change a lock lost for the notice after that vault's unlock, which may have come first.</summary>
    private void OnNotSavedAtLock(object? sender, DroppedEdit lost) => UiThread.Post(() =>
    {
        if (!_droppedEdits.Contains(lost))
        {
            _droppedEdits.Add(lost);
        }

        _shell?.ShowDroppedEdits();
    });

    private void ShowUnlock(string? home, string? message = null, VaultLockReason? reason = null)
    {
        if (_session is null || _window is null)
        {
            return;
        }

        // The shell leaves the tree rather than being hidden, and its view models are disposed, so
        // nothing derived from an open vault can outlive the lock, the search bar's hand back included.
        _agreeing?.Close();
        message = SayDroppedShare(message);
        _shell?.RememberDroppedEdit();
        var removal = HandOverRemoval();
        _shell?.Dispose();
        _shell = null;
        _copies.RemoveAll(copy => !copy.IsUnfinished);

        var next = _openNext;
        _openNext = null;

        _unlock?.Dispose();

        var screen = ++_unlockScreens;
        _unlock = new UnlockViewModel(
            _session, home, Pickers(_window), () => OnUnlocked(screen),
            UiThread.Post,
            message,
            next is null ? reason : null,
            KeePassXcConfigs,
            Clipboards(_window).TryPasteIntoAsync,
            ClientConnector.ForThisProcess)
        {
            CaptureWarning = _captureWarning,
            ComputerRemoval = Removal,
        };
        _unlock.TakeRemoval(removal);

        if (next is { } file)
        {
            _unlock.Offer(file.Path, file.Keyfile, file.HardwareKeySlot);
        }

        _unlock.Woken += OnUnlockWoken;
        _waitingList?.Watch(_unlock);

        ShowUnlockScreen();

        var then = _afterLock;
        _afterLock = null;

        if (then is not null && _unlock is { } unlock)
        {
            then(unlock);
        }
    }

    /// <summary>A lock that could not ask drops a received share that will not open again, so the next screen says so.</summary>
    private string? SayDroppedShare(string? said) =>
        _shell?.DropsShare != true ? said
        : said is null ? Keypaste.Desktop.Resources.Strings.ShareClosedByTheLock
        : said + " " + Keypaste.Desktop.Resources.Strings.ShareClosedByTheLock;

    private void ShowUnlockScreen()
    {
        if (_window is null || _unlock is null)
        {
            return;
        }

        if (Crashes is { } crashes)
        {
            crashes.Screen = "unlock";
        }

        _window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = _unlock };
    }

    /// <summary>Asks for the terms of use in a window over the main one, until Cancel, Escape, Agree or a lock closes it.</summary>
    private async Task<bool> AskTermsAsync(TermsOfUse terms, string agreement, Action agree)
    {
        if (_window is null || _agreeing is not null)
        {
            return false;
        }

        var asking = new TermsAgreementViewModel(terms, agreement, agree);
        _agreeing = new TermsAgreementWindow { DataContext = asking };
        try
        {
            await _agreeing.ShowDialog(_window).ConfigureAwait(true);
        }
        finally
        {
            _agreeing = null;
        }

        return asking.Agreed;
    }

    private void OnUnlocked(int screen)
    {
        if (_window is null || _session is null)
        {
            return;
        }

        // A lock can close the vault between its opening and this, so the unlock screen stays.
        if (!_session.IsUnlocked)
        {
            return;
        }

        // An unlock that finishes after its screen was replaced, by closing into the tray, opened a vault nobody is looking at.
        if (screen != _unlockScreens)
        {
            _session.Lock(VaultLockReason.Closed);
            return;
        }

        ShowOpened(_unlock);
    }

    /// <summary>Shows the vault <paramref name="form"/> opened with every other one locked.</summary>
    private void ShowOpened(UnlockViewModel? form)
    {
        if (_vaults is not { } vaults)
        {
            return;
        }

        vaults.HoldAccount();
        ShowShell(vaults.InView, form?.Notice);

        if (_shell is { } shell)
        {
            shell.UpgradeBackup = form?.UpgradeBackup;

            if (form?.News is { } news)
            {
                shell.ShowToast(news, ToastTone.Information);
            }

            TellAboutLogin();

            if (form?.ToolsToMove is { } move)
            {
                _ = shell.MoveToolsAsync(move.From, move.To);
            }
        }

        _requested?.Opened(vaults.InView.Session);
    }

    /// <summary>A vault unlocked on the card shows as if unlocked in the window, which stays where it is.</summary>
    private void ShowUnlockedOnCard(AppVaultSession session, UnlockViewModel form)
    {
        if (_shell is null && ReferenceEquals(session, _session))
        {
            // A lock can close the vault between its opening and this, so the unlock screen stays.
            if (session.IsUnlocked)
            {
                _unlock?.ClearTyped();
                ShowOpened(form);
            }
        }
        else
        {
            ShowUnlocked(session);
        }
    }

    /// <summary>A vault unlocked from its own form shows in the shell, or in a new one where every other vault locked while Touch ID or Windows Hello asked.</summary>
    private void ShowUnlocked(AppVaultSession session)
    {
        if (_shell is { } shell)
        {
            shell.UnlockedElsewhere(session);
        }
        else if (_vaults?.Unlocked.FirstOrDefault(vault => ReferenceEquals(vault.Session, session)) is { } open)
        {
            ShowShell(open, null);
            _requested?.Opened(session);
        }
    }

    /// <summary>The window's shell, built on <paramref name="anchor"/>, the open vault whose own screens it shows, listing every open vault.</summary>
    private void ShowShell(OpenVault anchor, string? notice)
    {
        if (_window is null)
        {
            return;
        }

        notice = SayDroppedShare(notice);
        notice = anchor.Session.TakeUsesNotSaved() ? (notice is null ? Keypaste.Desktop.Resources.Strings.UsesNotSaved : notice + " " + Keypaste.Desktop.Resources.Strings.UsesNotSaved) : notice;
        var removal = HandOverRemoval();
        _shell?.Dispose();
        _lockedAll = false;
        _shell = new ShellViewModel(
            anchor.Session,
            Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable),
            anchor.Authority,
            Clipboards(_window),
            Clock,
            UiThread.Post,
            _preferences,
            notice,
            Pickers(_window),
            OpenInPlace,
            WebLaunchers(_window),
            isInView: !KeyboardHold.GetIsElsewhere(_window),
            generators: _generators)
        {
            CaptureWarning = _captureWarning,
            ShareTransport = ShareTransport,
            SiteIcons = SiteIconsFor?.Invoke(_preferences!, _siteIconLimits, Clock, UiThread.Post, OpenSessions),
            LoginItem = Login,
            CliLink = CliLinkFor(),
            CliProgram = CliLinks.TargetFor(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AppContext.BaseDirectory, null, null)?.Program,
            GlobalSearch = _searchShortcut,
            Away = _away,
            BrowserHosts = BrowserHostsFor(),
            HandBack = HandBackToBrowser,
            OpenedAfterClosing = ShowUnlocked,
            OpenedHere = session => _requested?.Opened(session),
            FollowLockedForm = _waitingList is { } waitingList ? waitingList.Follow : null,
            HandBackFromSearch = HandBackFromSearch,
            Tools = ClientConnector.ForThisProcess,
            ComputerRemoval = Removal,
            Crashes = Crashes,
            Updates = _updates,
            Terms = _terms,
            DroppedEdits = _droppedEdits,
            HiddenSuggestions = _hiddenSuggestions!,
            Vaults = _vaults,
            Unanswered = _unanswered,
        };
        _shell.TakeRemoval(removal);
        _copies.RemoveAll(copy => !copy.IsUnfinished);
        _copies.Add(_shell.Clipboard);

        _window.FindControl<ContentControl>("Root")!.Content =
            new ShellView { DataContext = _shell, Commands = _commands };

        _shell.ShowDroppedEdits();
        _browsersUnsaid.ForEach(_shell.TakeBrowserCheck);
        _browsersUnsaid.Clear();
        _shell.LookForSuggestions();

        if (_heldLink is { } held)
        {
            _heldLink = null;
            _shell.TakeLink(held);
        }

        RefreshTray();

        if (_generateOnceOpen is { } asked)
        {
            _generateOnceOpen = null;

            if (Clock.GetElapsedTime(asked) <= SearchWaitsForUnlock)
            {
                UiThread.Post(() => _shell?.OpenGeneratorCommand.Press());
            }
        }
    }

    /// <summary>
    /// What a page's list asked keypaste to show. A locked vault's unlock is a request like any other, held in the list until it ends, which
    /// New login follows. New login comes up in the window over the browser, which keeps the keyboard until the person clicks.
    /// </summary>
    /// <returns>Null once shown, or why not, as while an earlier no holds a browser's requests back.</returns>
    private string? ShowAsked(BrowserShow what, string vault, Core.Browser.NewLoginPage page, string browser)
    {
        var needed = what == BrowserShow.Open ? null : _vaults?.Named(vault) ?? (_shell is null ? _vaults?.InView : null);

        if (needed is { Session.IsUnlocked: false } && (_vaults?.PathOf(needed.Session) ?? _unlock?.SelectedPath) is { } path)
        {
            var login = what == BrowserShow.NewLogin;

            if (_waitingList is not { } waitingList)
            {
                return "this keypaste holds no request for an unlock";
            }

            if (waitingList.AddFromBrowser(browser, path, login ? "add a login" : $"unlock {vault}", out var refusal) is not { } token)
            {
                return refusal;
            }

            _requested?.AskForBrowser(path, token, login ? () => ShowNewLogin(vault, page) : null);
        }
        else if (what == BrowserShow.NewLogin)
        {
            ShowNewLogin(vault, page);
        }
        else
        {
            OpenWindow();
        }

        return null;
    }

    private Task<string?> ShowAskedAsync(BrowserShow what, string vault, Core.Browser.NewLoginPage page, string browser, CancellationToken cancellationToken) =>
        ShowOnUiThreadAsync(() => ShowAsked(what, vault, page, browser), cancellationToken);

    private Task<string?> ShowLoginAsync(string vaultPath, EntryName login, CancellationToken cancellationToken) =>
        ShowOnUiThreadAsync(() => ShowLogin(vaultPath, login), cancellationToken);

    // Posted, not invoked, so a failure on the UI thread ends as any other there does, once the browser waiting on it is answered.
    internal static Task<string?> ShowOnUiThreadAsync(Func<string?> show, CancellationToken cancellationToken)
    {
        var answered = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        UiThread.Post(() =>
        {
            try
            {
                answered.SetResult(show());
            }
            catch
            {
                answered.TrySetResult("keypaste could not show it");
                throw;
            }
        });
        return answered.Task.WaitAsync(cancellationToken);
    }

    /// <summary>Shows one login of an open vault in the window, over the browser, which keeps the keyboard until the person clicks.</summary>
    /// <returns>Null once shown, or why not.</returns>
    private string? ShowLogin(string vaultPath, EntryName login)
    {
        if (_shell is not { } shell || _vaults?.Holding(vaultPath) is not { Session: { IsUnlocked: true } session })
        {
            return "the vault is locked";
        }

        // Before the window comes over the browser, so one for a login the vault no longer holds never does.
        var isShown = shell.OpenEntry(login, session);

        if ((isShown || shell.IsCovered) && !IsWindowInUse)
        {
            RaiseWindow();
        }

        return isShown ? null
            : shell.IsCovered ? "keypaste has something else open, which comes first"
            : "the vault no longer holds that login";
    }

    /// <summary>Opens the generator for a page over its browser, leaving the app's window as it is.</summary>
    /// <returns>Null once shown, or why not.</returns>
    private string? ShowGenerator(Core.Browser.PageGenerator page)
    {
        if (_shell is not { } shell || _vaults?.Holding(page.VaultPath) is not { Session: { IsUnlocked: true } session })
        {
            return "the vault is locked";
        }

        shell.Generators.OpenFor(page, session, shell.Clipboard);
        return null;
    }

    private void ShowNewLogin(string vault, Core.Browser.NewLoginPage page)
    {
        var inUse = IsWindowInUse;

        if (!inUse)
        {
            RaiseWindow();
        }

        _shell?.StartLogin(vault, page, awaitsClick: !inUse);
    }

    /// <summary>Whether keypaste's window is in front with the keyboard, so a request's unlock belongs there and not on a card over another app.</summary>
    private bool IsWindowInUse => _window is { } window && WindowKeyboard.Holds(window);

    /// <summary>Puts the window over the app in use, which keeps the keyboard until the person clicks the window.</summary>
    private void RaiseWindow()
    {
        if (_window is null || _desktop is null)
        {
            return;
        }

        _desktop.MainWindow ??= _window;
        DockIcon?.Invoke(true);

        if (!_window.IsVisible)
        {
            _window.ShowActivated = false;
            _window.Show();
            _window.ShowActivated = true;
        }

        // Windows restores it there without giving it the keyboard; elsewhere it is restored here.
        if (!OperatingSystem.IsWindows() && _window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        RaiseWithoutFocus?.Invoke(_window);
    }

    /// <summary>The unlock card, or null while none is up.</summary>
    internal UnlockCardWindow? UnlockCard => _requested?.Card;

    private RequestedUnlock RequestedUnlockFor(OpenVaults vaults) => new()
    {
        Waiting = () => _waitingList,
        IsWindowInUse = () => IsWindowInUse,
        IsAskedInWindow = vault => _shell is null || _shell.IsAsking(vault),
        VaultOnScreen = () => _shell is null ? _unlock?.SelectedPath : null,
        Locked = vault => _shell is null ? _session : LockedListed(vault)?.Session,
        PathOf = vaults.PathOf,
        NewForm = CardFormFor,
        NewCard = form =>
        {
            var card = UnlockCardWindow.MadeFor(WindowKeyboard, form, Clock);
            card.WatchCapture(_captureWarning);
            _desktop?.MainWindow ??= _window;
            return card;
        },
        ShowInWindow = ShowUnlockInWindow,
        SleepInWindow = vault =>
        {
            if (_shell is null)
            {
                _unlock?.OfferWaiting(vault);
                _unlock?.Sleep();
            }

            _waitingList?.SleepFormsFor(vault);
        },
        RaiseWindow = RaiseWindow,
        HandBack = HandBackToBrowser,
    };

    /// <summary>The window's form for a locked vault, put on screen: the unlock screen's where every vault is locked, otherwise the one in the list's room.</summary>
    /// <param name="vault">The vault.</param>
    /// <param name="replaces">Whether it takes the place of a vault being created on the unlock screen, asking first where something is typed there.</param>
    /// <returns>The form, or null while the person has something else under way there.</returns>
    private UnlockViewModel? ShowUnlockInWindow(string vault, bool replaces)
    {
        if (_shell is { } shell)
        {
            return LockedListed(vault) is { } locked ? shell.ShowLocked(locked.Session) : null;
        }

        if (replaces)
        {
            _unlock?.TakeHanded(vault);
        }
        else
        {
            _unlock?.OfferWaiting(vault);
        }

        return _unlock is { SelectedPath: { } shown } form && Core.Settings.ChosenVault.Same(shown, vault) ? form : null;
    }

    /// <summary>The listed vault at <paramref name="vault"/>, while it is locked and another vault is open.</summary>
    private OpenVault? LockedListed(string vault) =>
        _vaults?.Listed.FirstOrDefault(open => !open.Session.IsUnlocked && _vaults.PathOf(open.Session) is { } path && Core.Settings.ChosenVault.Same(path, vault));

    /// <summary>The card's own form for a locked vault, listing its waiting rows.</summary>
    private UnlockViewModel CardFormFor(AppVaultSession session, string vault)
    {
        UnlockViewModel? made = null;
        var form = made = new UnlockViewModel(
            session,
            _vaults!.Home,
            Pickers(_window!),
            () => UiThread.Post(() => ShowUnlockedOnCard(session, made!)),
            UiThread.Post,
            paste: Clipboards(_window!).TryPasteIntoAsync,
            tools: ClientConnector.ForThisProcess);
        form.Offer(vault);
        _waitingList?.Follow(form);
        return form;
    }

    /// <summary>The person pressed Unlock on the asleep screen: keypaste comes in front, and Touch ID or Windows Hello asks at once where it reopens the vault.</summary>
    private void OnUnlockWoken(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _unlock))
        {
            return;
        }

        BringWindowForward();
        AskQuickUnlockAtOnce();
    }

    /// <summary>This home's audit log, where a request to a locked vault that is refused or expires is recorded.</summary>
    private Core.Audit.AuditLog? OpenWaitingLog(string home) =>
        _waitingLog ??= Core.Audit.AuditLog.TryOpen(KeypasteHome.AuditPath(home), Clock, out var log, out _) ? log : null;

    /// <summary>
    /// The list a request to a locked vault waits in, with a browser's requests held in it too.
    /// </summary>
    private WaitingList WaitingListFor(OpenVaults vaults, RequestedUnlock requested, WaitingToUnlock waiting)
    {
        var unlocks = new Core.Browser.BrowserUnlocks(vaults.Pairings.File, waiting, Clock, () => vaults.Unlocked.Count == 0);
        var list = new WaitingList(
            vaults,
            waiting,
            Clock,
            reason => Console.Error.WriteLine($"keypaste: a request to a locked vault cannot reach this app: {reason}"))
        {
            BrowserUnlocks = unlocks,
            AskUnlock = (vault, held) => requested.AskForBrowser(vault, held.Token),
            BringForward = vault => requested.Ask(vault, forBrowser: false),
            IsShowing = () => requested.Card is not null || IsWindowInUse,
        };
        list.FormWoken += (_, form) =>
        {
            OpenWindow();
            form.AskQuickUnlockAtOnce();
        };
        // Another request waiting for the vault keeps keypaste in front after a browser's unlock in the window.
        list.Joined += (_, request) => requested.OtherJoined(request.Vault);

        return list;
    }

    /// <summary>Whether scroll bars hide until scrolled. The person may have changed the system's setting while away, so a window coming forward reads it again.</summary>
    internal bool ScrollBarsAutoHide
    {
        set => Resources[_scrollBarsAutoHide] = value;
    }

    private void OnColorValuesChanged(object? sender, Avalonia.Platform.PlatformColorValues values) => _ = FollowTrayInkAsync();

    private void RefreshTray() => UiThread.Post(() => _tray?.Refresh());

    private async Task FollowTrayInkAsync()
    {
        var dark = await TrayInk.IsDarkAsync(Tmds.DBus.Protocol.DBusAddress.Session).ConfigureAwait(false);
        UiThread.Post(() =>
        {
            if (_tray is { } tray)
            {
                tray.DarkInk = dark;
            }
        });
    }

    private async Task FollowScrollBarsAsync()
    {
        var autoHide = await SystemScrollBars.AutoHideAsync(Tmds.DBus.Protocol.DBusAddress.Session).ConfigureAwait(false);
        UiThread.Post(() => ScrollBarsAutoHide = autoHide);
    }

    /// <summary>Drops the vault and the unlock screen's password buffer.</summary>
    /// <remarks>
    /// <see cref="Application"/> is not disposable, so this is called from the desktop lifetime's
    /// shutdown rather than by the framework. CA1001 is an error in this repository and it is right
    /// to be: the two fields below are the vault and the master-password buffer.
    /// </remarks>
    public void Dispose()
    {
        InterfaceZoom.Changed -= KeepWindowLayout;
        _generatorWindows?.Dispose();
        _awayLock?.Dispose();
        _awayLock = null;
        _away = null;
        _activity?.Dispose();
        _activity = null;
        _shortcuts?.Dispose();
        _shortcuts = null;
        _shell?.Dispose();
        _shell = null;
        _requested?.Close();
        _unlock?.Dispose();
        _unlock = null;
        if (PlatformSettings is { } platform)
        {
            platform.ColorValuesChanged -= OnColorValuesChanged;
        }

        _tray?.Dispose();
        _tray = null;
        _searchShortcut?.Dispose();
        _searchShortcut = null;
        _updates?.Dispose();
        _updates = null;
        StopSettingUpBrowsers();

        _browserTaken?.Remove();
        _browserTaken = null;

        if (_activatable is not null)
        {
            _activatable.Activated -= OnActivated;
            _activatable = null;
        }

        StopAnswering();

        // An app ending after a crash keeps its hook until the process ends, so nothing further reaches the runtime.
        if (Crashes is not null && !_crashed)
        {
            Dispatcher.UnhandledException -= OnUnhandledException;
        }

        if (_preferences is not null)
        {
            _preferences.Changed -= OnPreferencesChanged;
        }

        _captureExclusion?.Dispose();
        _captureExclusion = null;
        _pictures?.Dispose();
        _pictures = null;

        _vaults?.Dispose();
        _vaults = null;
        _authority = null;
        _notifications?.Dispose();
        _notifications = null;
        _session = null;
    }
}
