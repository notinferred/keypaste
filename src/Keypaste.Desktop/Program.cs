using Avalonia;
using Keypaste.Core;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Login;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Recent;
using Keypaste.Core.Removal;
using Keypaste.Core.Updates;
using Keypaste.Desktop.Globalization;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Infrastructure;

namespace Keypaste.Desktop;

/// <summary>
/// The desktop app's entry point.
/// </summary>
/// <remarks>
/// <para>
/// <b>This process owns the vault it unlocks</b> and serves it to <c>keypaste mcp</c> on that
/// vault's endpoint while it is unlocked; a second app on the same vault is refused by name.
/// </para>
/// </remarks>
internal static class Program
{
    /// <summary>The flag that creates a vault through the core, reads it back, and exits without a window.</summary>
    /// <remarks>
    /// A CI runner has no display, so what a three-OS job can honestly assert about a published
    /// binary is that it starts, that its own code runs there, and that the KDBX path it wraps
    /// works on that operating system. That is what this does; it is not a substitute for the
    /// manual checklist in <c>docs/desktop-checklist.md</c>, and the workflow comment says so.
    /// </remarks>
    internal const string SelfTestFlag = "--selftest";

    /// <summary>The flag that makes the unlock card without showing it and says whether macOS made it a window that can take the keyboard.</summary>
    /// <remarks>Apart from <see cref="SelfTestFlag"/>, which must pass where there is no display.</remarks>
    internal const string CardCheckFlag = "--selftest-card";

    /// <summary>The flag that prints the version and exits, so a release can be checked against its tag.</summary>
    internal const string VersionFlag = "--version";

    /// <summary>How long a second start waits for the running app to answer, since it may still be starting.</summary>
    internal static readonly TimeSpan ReopenWait = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan _displayPoll = TimeSpan.FromSeconds(2);

    [STAThread]
    private static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        IcuFallback.Apply();

        if ((OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
            && DiagnosticsRelaunch.IsNeeded(Environment.GetEnvironmentVariable(DiagnosticsRelaunch.Variable), Environment.ProcessPath, OperatingSystem.IsWindows()))
        {
            int? relaunched = null;
            if (OperatingSystem.IsWindows())
            {
                relaunched = DiagnosticsRelaunch.Run(Environment.ProcessPath!, args);
            }
            else if (OperatingSystem.IsLinux())
            {
                // A successful replacement never returns here.
                relaunched = DiagnosticsRelaunch.Replace(Environment.ProcessPath!, args);
            }

            if (relaunched is { } code)
            {
                return code;
            }
        }
        else
        {
            _ = DiagnosticsRelaunch.ForgetOwnSetting(Environment.GetEnvironmentVariable, Environment.SetEnvironmentVariable);
        }

        _ = MemoryDumps.TryPrevent();

        if (TryRunHeadless(args, Console.Out, Console.Error, out var exitCode))
        {
            return exitCode;
        }

        var home = KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));
        var browserHosts = BrowserHostSetup.ForThisProcess();
        var login = LoginItems.ForThisProcess();
        var linuxRoute = login is XdgAutostart ? InstallRoute.ForThisProcess(KeypasteProgram.App) : null;

        return Run(
            args,
            home,
            CliLinks.ForThisProcess(),
            OnceADisplayIsAwake(claim =>
            {
                var preferences = new DesktopPreferences(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));
                using var crashes = StartCrashReports(preferences);

                return Configured(
                    () => new App
                    {
                        Claim = claim,
                        Preferences = preferences,
                        // The system has one login item even when copies use different KEYPASTE_HOME folders.
                        Login = login is null ? null : new LoginPreference(KeypasteHome.Resolve(null), login),
                        Crashes = crashes,
                        DockIcon = OperatingSystem.IsMacOS() ? MacDock.Show : null,
                        OpenAgain = OperatingSystem.IsMacOS() ? MacForward.Come : null,
                        FollowStart = OperatingSystem.IsMacOS() ? MacStart.Follow : null,
                        HideApp = OperatingSystem.IsMacOS() ? MacDock.Hide : null,
                        WindowCover = OperatingSystem.IsMacOS() ? () => new MacWindowCover() : null,
                        SendBehind = OperatingSystem.IsMacOS() ? null : WindowLowering.SendBehind,
                        RaiseWithoutFocus = WindowRaising.RaiseWithoutFocus,
                        WindowKeyboard = OperatingSystem.IsMacOS() ? new MacWindowKeyboard() : new SystemWindowKeyboard(),
                        HandedPath = HandedFile.FromArguments(args, Environment.CurrentDirectory),
                        HandedLink = HandedLink.FromArguments(args),
                        BrowserHostsFor = () => browserHosts,
                        SetsUpBrowsers = true,
                        GlobalShortcutFor = PlatformShortcut.ForThisProcess,
                        AwayFor = PlatformAway.ForThisProcess,
                        UpdaterFor = CoreUpdater.ForThisProcess,
                        SiteIconsFor = SiteIcons.FromLibrary,
                        KeePassXcConfigs = KeePassXcDatabases.LocalConfigPaths,
                        RouteFor = () => linuxRoute ?? InstallRoute.ForThisProcess(KeypasteProgram.App),
                        MoveFor = MoveToApplications.ForThisProcess,
                        AppRemovalFor = route => AppRemoval.ForThisProcess(route, KeypasteProgram.App),
                        NotRemoved = args.Contains(AppRemoval.NotRemovedFlag, StringComparer.Ordinal),
                    },
                    showsInDock: !App.StartsForRequest(args)).StartWithClassicDesktopLifetime(args);
            }),
            Console.Error,
            ReopenWait,
            browserHosts.Hosts,
            // A moved AppImage must be followed even when this start hands off. Mac migration waits for the window.
            linuxRoute is not null && LoginDefault.Installed(linuxRoute) ? login : null,
            XdgLinkHandler.ForThisProcess(),
            XdgMenuEntry.ForThisProcess());
    }

    private static Func<AppClaim, int> OnceADisplayIsAwake(Func<AppClaim, int> start) =>
        OperatingSystem.IsMacOS() ? new DisplayWait(new MacSession(), Console.Error, _displayPoll).Before(start) : start;

    /// <summary>
    /// Runs the app as the one process for this user and home, or hands a start to the process that already is.
    /// </summary>
    /// <param name="args">The process's arguments, where <c>--background</c> marks a start at login, <c>--for-request</c> a start by a request that found keypaste closed, and the first that is no flag names a file for the unlock screen or a <c>keypaste:</c> link.</param>
    /// <param name="home">keypaste's home, whose <see cref="UninstalledMark"/> a start that is not a request's clears once it holds the claim, and a request's start exits on.</param>
    /// <param name="cliLink">The link a terminal finds <c>keypaste</c> through, which every start keeps current, one the running app takes included, though a request's start only once it holds the claim; null where there is none.</param>
    /// <param name="start">Runs the app under its claim and returns its exit code.</param>
    /// <param name="stderr">Where a start the running app never answered says so.</param>
    /// <param name="wait">How long to wait for the running app to answer.</param>
    /// <param name="browserHosts">The browsers' manifests, which every start re-points as it does the link; null where there is no <c>keypaste</c> to name.</param>
    /// <param name="loginItem">The open-at-login entry, which every start re-points from a program since moved, as an AppImage is; null where there is none.</param>
    /// <param name="links">Linux's handler for <c>keypaste:</c> links, which every start points at the running program; null elsewhere, where the installer registers the scheme.</param>
    /// <param name="menuEntry">A bare AppImage's entry in the applications menu, which every start points at the running AppImage; null for any other copy, which its installer lists.</param>
    /// <returns>The app's exit code, 0 when the running app showed its window, or 1 when it never answered.</returns>
    internal static int Run(string[] args, string home, ICliLink? cliLink, Func<AppClaim, int> start, TextWriter stderr, TimeSpan wait, BrowserHosts? browserHosts = null, ILoginItem? loginItem = null, XdgLinkHandler? links = null, XdgMenuEntry? menuEntry = null)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(stderr);

        var forRequest = App.StartsForRequest(args);

        // A start by a request writes only once it holds the claim, so one that exits on a claim keypaste uninstall holds writes nothing.
        if (!forRequest)
        {
            KeepCurrent();
        }

        AppClaim? claim = null;

        try
        {
            if (!AppClaim.TryAcquire(home, out claim))
            {
                // A start at login, or by a request while another start is under way, leaves the running app as it is.
                if (LoginItems.StartsAtLogin(args) || forRequest)
                {
                    return 0;
                }

                if (OperatingSystem.IsWindows())
                {
                    WindowsForeground.LetAnyProcessTakeIt();
                }

                if (AppClaim.AskToShow(home, wait, out claim, out var heard, HandedFile.HandedBy(args, Environment.CurrentDirectory)))
                {
                    return 0;
                }

                if (claim is null)
                {
                    stderr.WriteLine(heard
                        ? "keypaste is already running and busy; its window shows once it is free."
                        : "keypaste is already running and did not answer; open it from its menu bar or tray icon.");
                    return 1;
                }
            }

            if (forRequest)
            {
                // An uninstall that finished after the request found keypaste closed leaves the copy it started nothing to do.
                if (UninstalledMark.IsLeft(home))
                {
                    return 0;
                }

                KeepCurrent();
            }
            else
            {
                UninstalledMark.Clear(home);
            }

            return start(claim);
        }
        finally
        {
            claim?.Dispose();
        }

        void KeepCurrent()
        {
            cliLink?.KeepCurrent();
            browserHosts?.KeepCurrent();
            loginItem?.KeepCurrent();
            links?.KeepCurrent();
            menuEntry?.KeepCurrent();
        }
    }

    /// <summary>
    /// The crash reports of a run under the home's claim, as every start of the app composes them: the process's hooks set,
    /// an earlier run that ended unreported found by its marker, and the sender started once the person has agreed and while the switch is on.
    /// Disposing it at the run's end removes the marker.
    /// </summary>
    /// <param name="preferences">The <c>app.toml</c> the run is composed from.</param>
    internal static CrashReporting StartCrashReports(DesktopPreferences preferences)
    {
        var crashes = CrashReporting.ForThisProcess(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable), preferences);
        crashes.Hook();
        crashes.Start();
        return crashes;
    }

    /// <summary>
    /// Handles the flags that must never open a window, so a runner with no display can run them.
    /// </summary>
    /// <returns><see langword="true"/> if a flag was handled and the app should exit with <paramref name="exitCode"/>.</returns>
    internal static bool TryRunHeadless(string[] args, TextWriter stdout, TextWriter stderr, out int exitCode)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (Array.Exists(args, a => string.Equals(a, VersionFlag, StringComparison.Ordinal)))
        {
            stdout.WriteLine(CoreInfo.Version);
            exitCode = 0;
            return true;
        }

        if (Array.Exists(args, a => string.Equals(a, SelfTestFlag, StringComparison.Ordinal)))
        {
            exitCode = SelfTest.Run(stdout, stderr);
            return true;
        }

        if (Array.Exists(args, a => string.Equals(a, CardCheckFlag, StringComparison.Ordinal)))
        {
            exitCode = SelfTest.RunCard(stdout, stderr);
            return true;
        }

        if (WindowsHelloKeyCommand.TryRun(args, WindowsHelloKeys.ForThisProcess(), stderr, out exitCode))
        {
            return true;
        }

        if (TouchIdKeysCommand.TryRun(args, OperatingSystem.IsMacOS() ? TouchIdKeys.ForThisMac(unexpected: null, unadmittedHoldsNone: false) : null, stderr, out exitCode))
        {
            return true;
        }

        exitCode = 0;
        return false;
    }

    /// <summary>The Avalonia configuration, also used by the previewer and by headless tests.</summary>
    internal static AppBuilder BuildAvaloniaApp() => Configured(() => new App());

    // Avalonia applies ShowInDock as its run loop starts, after Launch has set the Dock icon, so the two must agree.
    // Its own app menu items go too: keypaste's name its Hide and Quit and put Hide others on ⌥⌘H.
    private static AppBuilder Configured(Func<App> app, bool showsInDock = true) =>
        AppBuilder.Configure(app)
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions { ShowInDock = showsInDock, DisableDefaultApplicationMenuItems = true })
            .WithBundledFonts();
}
