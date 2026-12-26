using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Activity;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Browser;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Linking;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Core.Removal;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Core.Updates;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.GlobalShortcuts;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Terms;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.GlobalShortcuts;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.ViewModels.Agents;
using Keypaste.Desktop.Tests.ViewModels.Items;
using Keypaste.Desktop.Theme.Controls;
using Keypaste.Desktop.ViewModels.Agents;
using Keypaste.Desktop.ViewModels.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Projects;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Security;
using Keypaste.Desktop.ViewModels.Settings;
using Keypaste.Desktop.ViewModels.Sheets;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Suggestions;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Search;
using Keypaste.Desktop.Views.Security;
using Keypaste.Desktop.Views.Settings;
using Keypaste.Desktop.Views.Sheets;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// Draws every screen of the app with a demo vault, for <see cref="ScreenRenderer"/>'s layout checks and
/// <see cref="ScreenExport"/>'s files. Add a screen by adding a <see cref="Save"/> call to one of <see cref="_screens"/>.
/// </summary>
internal static partial class ScreenDrawing
{
    private const string _master = "correct horse battery staple";

    /// <summary>The demo vault's master password, for screens drawn from another file.</summary>
    internal const string Master = _master;
    private const int _width = 1280;
    private const int _height = 800;

    /// <summary>The drawings' window width, at which a state is drawn unless a check asks for another.</summary>
    internal const int DrawingWidth = _width;

    private static readonly EntryName _apiHome = ProjectVariables.Home("acme-api");
    private static readonly EntryName _openAi = new("Services", "OpenAI");

    /// <summary>The agents screen, drawn apart from <see cref="ScreenNames"/> since it is asynchronous and sets up its own vault.</summary>
    internal const string Agents = "agents";

    // A keyboard check needs the original render and every assertion, with no files for an export.
    internal const string NoExport = "";

    /// <summary>Set while a test walks frames for reach, for <see cref="Save"/> to add what is wrong in each, such as a control cut off, instead of writing it.</summary>
    internal static List<string>? CutOff { get; set; }

    /// <summary>Set while a test walks frames, for <see cref="Save"/> to hand it each frame's window and name after drawing it.</summary>
    internal static Action<TopLevel, string>? EachFrame { get; set; }

    /// <summary>A group of screens: its name, whether it draws from the demo vault, and how it draws into a folder.</summary>
    private sealed record Screen(string Name, Action<DemoVault, string> Draw, bool UsesDemo = true);

    /// <summary>Every group <see cref="DrawEveryScreen"/> draws, in its order.</summary>
    private static readonly Screen[] _screens =
    [
        new("unlock", DrawUnlock),
        new("shell", DrawShell),
        new("env", DrawEnv),
        new("no-environments", (_, output) => DrawNoEnvironments(output), UsesDemo: false),
        new("approval", (_, output) => DrawApproval(output), UsesDemo: false),
        new("components", (_, output) => DrawComponents(output), UsesDemo: false),
        new("component-states", (_, output) => DrawComponentStates(output), UsesDemo: false),
        new("secrets", DrawSecrets),
        new("title-bars", DrawTitleBars),
        new("lock-and-import", DrawLockAndImport),
        new("prompts", (_, output) => DrawPrompts(output), UsesDemo: false),
        new("same-name-items", (_, output) => DrawSameNameItems(output), UsesDemo: false),
        new("trash", DrawTrashWithRows),
        new("hardware-key", (_, output) => DrawHardwareKey(output), UsesDemo: false),
        new("small-screens", DrawSmallScreens),
        new("drops", DrawDrops),
        new("polish", DrawPolish),
        new("empty-vault", DrawEmptyVault),
        new("several-vaults", DrawSeveralVaults),
        new("updates", DrawUpdates),
        new("removal", DrawRemoval),
    ];

    /// <summary>The names of <see cref="_screens"/>, for a test row each.</summary>
    internal static IEnumerable<string> ScreenNames => _screens.Select(screen => screen.Name);

    /// <summary>The security prompts, each drawn into a folder; they must draw the same whatever the language's direction.</summary>
    internal static IReadOnlyDictionary<string, Action<string>> Prompts { get; } = new Dictionary<string, Action<string>>(StringComparer.Ordinal)
    {
        ["approval"] = output => DrawApproval(output),
        ["prompts"] = DrawPrompts,
        ["terms"] = DrawTerms,
    };

    /// <summary>Every group of screens into one folder, sharing one demo vault.</summary>
    internal static void DrawEveryScreen(string output)
    {
        using var demo = new DemoVault();

        foreach (var screen in _screens)
        {
            screen.Draw(demo, output);
        }
    }

    /// <summary>One group of screens, with a demo vault of its own when it draws from one.</summary>
    internal static void DrawScreen(string name, string output)
    {
        var screen = _screens.Single(screen => screen.Name == name);
        using var demo = screen.UsesDemo ? new DemoVault() : null;
        screen.Draw(demo!, output);
    }

    /// <summary>
    /// Settings › About's updates while a release downloads in the background, and once it is ready, with the notice at the
    /// window's foot; then the notice once automatic installs are turned off, a refused download, the first start on the new version,
    /// and Install updates automatically held off while Check for updates automatically is off; then each copy that can't
    /// update itself.
    /// </summary>
    private static void DrawUpdates(DemoVault demo, string output)
    {
        static Panel WithUpdateResult(SettingsViewModel settings, AppUpdates updates) => new()
        {
            Children =
            {
                new SettingsView { DataContext = settings },
                new UpdateResultView { DataContext = updates, Margin = WindowChrome.NoticeMargin, VerticalAlignment = VerticalAlignment.Bottom },
            },
        };

        using var updater = new RenderedUpdater();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: demo.Home);
        var preferences = new DesktopPreferences(demo.Home);
        preferences.Update(settings => settings with { InstallUpdatesAutomatically = true });
        using var updates = new AppUpdates(updater, preferences, new ManualClock(AppClock.Start), action => action());
        using var settings = new SettingsViewModel(session, demo.Home, preferences, new FakeVaultFilePicker()) { Updates = updates };

        _ = updates.CheckNowCommand.ExecuteAsync(null);
        var window = Show(new SettingsView { DataContext = settings });
        window.ShowUpdates(updates);
        window.Height = 1900 * InterfaceZoom.Factor;
        Save(window, output, "04e-settings-updating");

        updater.Finish();
        WindowInput.Drain();
        Save(window, output, "04d-settings-update-ready");

        // The notice strip at the window's foot, in a window of the design's reference size (212).
        window.Height = _height;
        WindowInput.Drain();
        Save(window, output, "04p-update-ready-strip");
        window.Height = 1900 * InterfaceZoom.Factor;

        settings.InstallUpdates = false;
        WindowInput.Drain();
        Save(window, output, "04l-settings-update-ready-install-off");
        window.Close();

        preferences.Update(settings => settings with { InstallUpdatesAutomatically = true });
        using var refusing = new RenderedUpdater { Refusal = Core.Updates.UpdateRefusal.SignatureInvalid };
        using var refused = new AppUpdates(refusing, preferences, new ManualClock(AppClock.Start), action => action()) { Web = new DrawnWebLauncher() };
        using var refusedSettings = new SettingsViewModel(session, demo.Home, preferences, new FakeVaultFilePicker()) { Updates = refused };
        Wait(refused.CheckNowCommand.ExecuteAsync(null));
        var failed = Show(WithUpdateResult(refusedSettings, refused));
        failed.ShowUpdates(refused);
        failed.Height = 1900 * InterfaceZoom.Factor;
        Save(failed, output, "04n-settings-update-refused");
        failed.Close();

        preferences.KeepUpdateRecords(null, "1.0.0");
        using var afterUpdate = new RenderedUpdater();
        using var updated = new AppUpdates(afterUpdate, preferences, new ManualClock(AppClock.Start), action => action()) { Web = new DrawnWebLauncher() };
        using var updatedSettings = new SettingsViewModel(session, demo.Home, preferences, new FakeVaultFilePicker()) { Updates = updated };
        updated.Start();
        var unlock = Show(WithUpdateResult(updatedSettings, updated));
        unlock.ShowUpdates(updated);
        unlock.Height = 1900 * InterfaceZoom.Factor;
        Save(unlock, output, "04m-updated-notice");

        updatedSettings.CheckForUpdates = false;
        updated.DismissNoticeCommand.Execute(null);
        WindowInput.Drain();
        Save(unlock, output, "04o-settings-install-held-off");
        unlock.Close();

        DrawCannotUpdateItself(session, demo.Home, output, "04f-settings-cannot-update", new InstallRoute(InstalledBy.Unknown, null, null));
        DrawCannotUpdateItself(session, demo.Home, output, "04g-settings-on-disk-image", new InstallRoute(InstalledBy.DiskImage, null, null));
        DrawCannotUpdateItself(session, demo.Home, output, "04h-settings-move-refused", new InstallRoute(InstalledBy.DiskImage, null, null), refuseMove: true);
        DrawCannotUpdateItself(session, demo.Home, output, "04i-settings-from-archive", new InstallRoute(InstalledBy.Archive, null, null));
        DrawCannotUpdateItself(session, demo.Home, output, "04j-settings-package-manager", new InstallRoute(InstalledBy.Apt, null, "sudo apt update && sudo apt install --only-upgrade keypaste"));
        DrawCannotUpdateItself(session, demo.Home, output, "04k-settings-on-another-disk", new InstallRoute(InstalledBy.OtherVolume, null, null));
    }

    /// <summary>Settings › About's updates for a copy that can't update itself, saying who updates it and offering what fixes it.</summary>
    private static void DrawCannotUpdateItself(AppVaultSession session, string home, string output, string name, InstallRoute route, bool refuseMove = false)
    {
        var preferences = new DesktopPreferences(home);
        using var updates = new AppUpdates(null, preferences, new ManualClock(AppClock.Start), action => action())
        {
            Route = route,
            Web = new DrawnWebLauncher(),
            MoveToApplications = () => UpdateInstall.Refused(UpdateRefusal.CannotReplace),
        };
        using var settings = new SettingsViewModel(session, home, preferences, new FakeVaultFilePicker()) { Updates = updates };

        if (refuseMove)
        {
            Wait(updates.MoveToApplicationsCommand.ExecuteAsync(null));
        }

        var window = Show(new SettingsView { DataContext = settings });
        window.Height = 1900 * InterfaceZoom.Factor;
        Save(window, output, name);
        window.Close();
    }

    /// <summary>
    /// Help › Uninstall keypaste…: the menu entry, the dialog over the unlock screen with every vault locked, then over the
    /// window, at the normal and the smallest size: where the whole of keypaste goes, where the app is left for the person, what it says when
    /// the link stays, and when the app could not be removed.
    /// </summary>
    private static void DrawRemoval(DemoVault demo, string output)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["HOME"] = demo.Home,
            ["USERPROFILE"] = demo.Home,
            ["XDG_CONFIG_HOME"] = Path.Combine(demo.Home, ".config"),
            ["APPDATA"] = Path.Combine(demo.Home, "AppData", "Roaming"),
            ["LOCALAPPDATA"] = Path.Combine(demo.Home, "AppData", "Local"),
        };
        var machine = McpClientMachine.From(name => variables.GetValueOrDefault(name), McpClientMachine.CurrentPlatform);
        var cursor = McpClientCatalog.Find("cursor")!.Configuration!.PathOn(machine)!;
        Directory.CreateDirectory(Path.GetDirectoryName(cursor)!);
        File.WriteAllText(cursor, """{"mcpServers": {"keypaste": {"command": "k"}}}""");

        var program = Path.Combine(demo.Home, "app", OperatingSystem.IsWindows() ? "keypaste.exe" : "keypaste");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllText(program, string.Empty);
        var home = Path.Combine(demo.Home, ".keypaste");
        Directory.CreateDirectory(home);
        File.WriteAllText(Path.Combine(home, KeypasteHome.SettingsFileName), string.Empty);
        File.WriteAllText(Path.Combine(home, KeypasteHome.AuditFileName), string.Empty);
        var registryRoot = $@"Software\keypaste-tests\{Guid.NewGuid():n}";

        var userProfile = Environment.GetEnvironmentVariable("HOME");

        try
        {
            // The dialog writes the home folder as ~, read from HOME on macOS and Linux.
            Environment.SetEnvironmentVariable("HOME", demo.Home);
            var places = HostPlaces.From(name => variables.GetValueOrDefault(name), McpClientMachine.CurrentPlatform, registryRoot);
            var hosts = new BrowserHosts(places, OperatingSystem.IsWindows() ? new RegistryHostKeys() : null, new HostProgram(program));
            hosts.TurnOn(HostBrowser.Chrome);

            var link = FakeCliLink.At(CliLinkState.ThisCopy, location: "/usr/local/bin/keypaste", answer: new CliLinkResult(CliLinkOutcome.Cancelled));
            ComputerRemovalViewModel Removal(AppRemoval? app) => new(
                () => new ComputerRemoval(machine, new NothingRuns()) { Browsers = hosts, TerminalLink = link, Login = new RecordingLoginItem() },
                home,
                new InstallRoute(InstalledBy.App, new UpdateTarget(UpdateKind.MacBundle, Architecture.Arm64, "/Applications/keypaste.app"), null),
                TimeProvider.System,
                () => { },
                () => { },
                () => { },
                [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "Personal.kdbx")])
            {
                App = app,
            };
            var mac = new RecordedRemoval().App();

            using (var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start)))
            using (var unlock = new UnlockViewModel(session, demo.Home, new FakeVaultFilePicker(), () => { }) { ComputerRemoval = () => Removal(mac) })
            {
                var window = Show(new UnlockView { DataContext = unlock });
                unlock.AskRemoval();
                Until(() => unlock.Removal?.Stage == RemovalStage.Confirming);
                Save(window, output, "04h-uninstall-over-the-unlock-screen");
                (window.Width, window.Height) = (720 * InterfaceZoom.Factor, 520 * InterfaceZoom.Factor);
                Save(window, output, "04h-uninstall-over-the-unlock-screen-720");
                window.Close();
            }

            AppRemoval? app = mac;
            using var shell = new RenderedShell(computerRemoval: () => Removal(app));
            shell.Window.UseMenuButton(AppMenu.Flyout(shell.Commands.AppMenu, shell.Commands.Menus));
            SaveHelpMenu(shell.Window, output, "04i-help-uninstall-keypaste");

            Ask(mac);
            SaveBoth("04f-uninstall-over-the-window");

            var settings = shell.Shell.Removal!.Rows.First(row => row.HasChoice).Choice!;
            settings.Goes = false;
            SaveBoth("04q-uninstall-keeping-the-settings");
            settings.Goes = true;

            Wait(shell.Shell.Removal!.RemoveCommand.ExecuteAsync(null));
            SaveBoth("04g-uninstall-unfinished");

            shell.Shell.Removal!.CloseCommand.Execute(null);
            Ask(null);
            SaveBoth("04j-uninstall-what-is-left");

            shell.Shell.Removal!.CancelCommand.Execute(null);
            Ask(mac);
            shell.Shell.Removal!.ShowAppStayed();
            SaveBoth("04k-uninstall-app-stayed");
            shell.Shell.Removal!.CloseCommand.Execute(null);

            foreach (var (tool, servers) in new[] { ("vscode", "servers"), ("claude-desktop", "mcpServers") })
            {
                var file = McpClientCatalog.Find(tool)?.Configuration?.PathOn(machine);

                if (file is not null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, $"{{\"{servers}\": {{\"keypaste\": {{\"command\": \"k\"}}}}}}");
                }
            }

            foreach (var browser in new[] { HostBrowser.Brave, HostBrowser.Edge, HostBrowser.Firefox })
            {
                hosts.TurnOn(browser);
            }

            File.WriteAllText(McpConfigFile.BackupPath(cursor), "{}");
            File.WriteAllText(Path.Combine(home, "Household budget and insurance papers, 2019 to 2026.xlsx"), string.Empty);
            Ask(new RecordedRemoval().App(package: true, everyone: true));
            SaveBoth("04r-uninstall-everything-that-can-apply");

            shell.Shell.Removal!.CancelCommand.Execute(null);
            link = FakeCliLink.At(CliLinkState.Absent);

            foreach (var (tool, text) in new[] { ("claude-code", """{"mcpServers": {"keypaste": {"command": "k"}}}"""), ("gemini-cli", "{ not json") })
            {
                var file = McpClientCatalog.Find(tool)!.Configuration!.PathOn(machine)!;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text);
            }

            Ask(mac);
            SaveBoth("04s-uninstall-tools-it-will-leave");
            Wait(shell.Shell.Removal!.RemoveCommand.ExecuteAsync(null));
            SaveBoth("04t-uninstall-tools-left");

            using (var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start)))
            using (var unlock = new UnlockViewModel(session, demo.Home, new FakeVaultFilePicker(), () => { }))
            {
                unlock.TakeRemoval(shell.Shell.HandOverRemoval());
                var window = Show(new UnlockView { DataContext = unlock });
                Save(window, output, "04u-uninstall-tools-left-after-a-lock");
                window.Close();
            }

            void Ask(AppRemoval? by)
            {
                app = by;
                shell.Shell.AskRemoval();
                Until(() => shell.Shell.Removal?.Stage == RemovalStage.Confirming);
            }

            void SaveBoth(string name)
            {
                var (width, height) = (shell.Window.Width, shell.Window.Height);
                shell.Window.Height = _height * InterfaceZoom.Factor;
                Save(shell.Window, output, name);
                shell.Window.Width = 720 * InterfaceZoom.Factor;
                shell.Window.Height = 520 * InterfaceZoom.Factor;
                Save(shell.Window, output, name + "-720");
                (shell.Window.Width, shell.Window.Height) = (width, height);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", userProfile);

            if (OperatingSystem.IsWindows())
            {
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(registryRoot, throwOnMissingSubKey: false);
            }
        }
    }

    /// <summary>The menu button's menus with Help open, as a person sees Help › Uninstall keypaste… off macOS.</summary>
    private static void SaveHelpMenu(Window window, string output, string name)
    {
        WindowInput.Drain();
        var (menu, drawn) = Menus.Open(window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "MenuButton"));
        var help = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Keypaste.Desktop.Resources.Strings.HelpMenu));
        help.IsSubMenuOpen = true;
        WindowInput.Drain();

        Save(drawn, output, $"{name}-menus");

        if (help.Items.OfType<MenuItem>().FirstOrDefault() is { } first && TopLevel.GetTopLevel(first) is { } submenu)
        {
            Save(submenu, output, $"{name}-help");
        }

        help.IsSubMenuOpen = false;
        menu.Hide();
        WindowInput.Drain();
        Menus.WaitOutTheExit(menu);
    }

    /// <summary>
    /// Two vaults in the local account, as the target's window draws them: Personal and Acme open side by side, All Accounts
    /// listing both, and Acme locked on its own with its unlock form while Personal stays open.
    /// </summary>
    private static void DrawSeveralVaults(DemoVault demo, string output)
    {
        var clock = new ManualClock(AppClock.Start);
        var personalPath = Path.Combine(demo.Home, "Personal.kdbx");

        using (var personal = ClaimedVault.Create(personalPath, _master))
        {
            personal.AddEntry(new VaultEntry { Title = "gmail", Username = "maya@example.com", Password = "demo-gm-3a11", Url = "https://mail.google.com" });
            personal.AddEntry(new VaultEntry { Title = "netflix", Username = "maya.o", Password = "demo-nf-82Lq", Url = "https://netflix.com" });
            personal.AddEntry(new VaultEntry { Title = "home wifi", Password = "demo-wifi-f3a9", Notes = "Router in the hall cupboard." });
            personal.Save();
        }

        // The open vaults own every session and authority made here.
#pragma warning disable CA2000
        using var vaults = new OpenVaults(
            new AppVaultSession(CheapKeyDerivation.Policy, clock, home: demo.Home),
            () => new AppVaultSession(CheapKeyDerivation.Policy, clock, home: demo.Home),
            (open, session) => new AppAuthority(session, approverOverride: null, () => new NobodyToAsk(), turns: open.Turns, otherKeys: () => open.KeysBesides(session), pairings: open.Pairings));
#pragma warning restore CA2000
        var acme = vaults.Add(demo.Path);

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, vaults.InView.Session.TryUnlock(personalPath, master.Value));
            Assert.Equal(UnlockOutcome.Opened, acme.Session.TryUnlock(demo.Path, master.Value));
        }

        using var shell = new ShellViewModel(vaults.InView.Session, demo.Home, vaults.InView.Authority, clipboard: new FakeClipboard(), clock: clock, picker: new FakeVaultFilePicker()) { Vaults = vaults };
        var window = new MainWindow { Width = _width * InterfaceZoom.Factor, Height = _height * InterfaceZoom.Factor };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();

        shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "acme"));
        var logins = Assert.IsType<EntriesViewModel>(shell.Content);
        logins.ChooseKindCommand.Execute(ItemPlace.Logins);
        logins.Selected = logins.Rows.First(row => row.Title == "linear");
        Save(window, output, "95-vaults-two-open");
        logins.ChooseKindCommand.Execute(ItemPlace.All);

        // The vault menu on the sidebar's heading, listing both vaults, the one in view ticked.
        SaveMenu(window, "VaultHeading", output, "95b-vault-menu");
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.AllVaults).Command.Execute(SearchScope.AllVaults);
        shell.SearchBar.Run("i");
        Save(window, output, "96-search-all-vaults");
        shell.SearchBar.ScopeChoices.Single(choice => choice.Scope == SearchScope.ThisVault).Command.Execute(SearchScope.ThisVault);
        shell.SearchBar.Clear();

        shell.Current = Destinations.Of(DestinationKind.Recommendations);
        Save(window, output, "95-vaults-security");

        shell.Current = Destinations.Of(DestinationKind.Settings);
        Assert.IsType<SettingsViewModel>(shell.Content).Section = SettingsSectionChoice.ThisVault;
        Save(window, output, "95-vaults-settings");

        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        Save(window, output, "95-vaults-agents");

        shell.Current = Destinations.Of(DestinationKind.Entries);
        vaults.LockAlone(acme);
        clock.Advance(TimeSpan.FromSeconds(1));
        shell.ShowVaultFromMenuCommand.Execute(shell.VaultMenuRows.Single(row => row.Title == "acme"));
        var locked = Assert.IsType<LockedVaultViewModel>(shell.Content).Unlock;
        Save(window, output, "95-vaults-one-locked");

        foreach (var c in "not the password")
        {
            locked.Type(c);
        }

        Wait(locked.UnlockAsync());
        Save(window, output, "95b-vaults-one-locked-wrong-password");

        window.Close();
    }

    /// <summary>
    /// The title bar's search in each of its states: at rest, pointed at, focused by a click with recent searches and top items, focused by
    /// keyboard with its ring, typing with mixed suggestions, a search's results, one with terms, none found, the scope pill's menu, the filter form in the
    /// dropdown's place filled from the bar and with more options, and focused and typing in a 720-wide window; the zoom draws each again.
    /// </summary>
    private static void DrawSearchBar(Window window, ShellViewModel shell, string output)
    {
        var bar = shell.SearchBar;
        var field = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == ShellView.SearchName);
        LetTheSearchRest(window);
        Assert.False(field.IsKeyboardFocusWithin || bar.IsDropdownOpen, "18a: the search is not at rest");
        Save(window, output, "18a-search-rest");

        WindowInput.Hover(window, field);
        Save(window, output, "18b-search-hover");
        WindowInput.Leave(window);

        WindowInput.Tap(window, field);
        WindowInput.Leave(window);
        WaitOutTheDropdown(window);
        Assert.True(field.IsFocused && bar.IsDropdownOpen, "18c: a click does not give the search the keyboard with its dropdown open");
        Save(window, output, "18c-search-focused-empty");

        LetTheSearchRest(window);
        field.Focus(NavigationMethod.Tab);
        WaitOutTheDropdown(window);
        Assert.True(field.IsFocused && bar.IsDropdownOpen, "18i: Tab does not give the search the keyboard with its dropdown open");
        Save(window, output, "18i-search-keyboard-focused");

        WindowInput.Type(window, "wor");
        WaitOutTheDropdown(window);
        Save(window, output, "18d-search-typing");

        bar.Run("wor");
        WaitOutTheDropdown(window);
        Save(window, output, "18e-search-results");

        // The search in effect, the field holding the keyboard again: its menu ends with Save this search.
        LetTheSearchRest(window);
        field.Focus(NavigationMethod.Pointer);
        WaitOutTheDropdown(window);
        Assert.Contains(bar.Suggestions, row => row.Kind == SuggestionKind.SaveSearch);
        Save(window, output, "18n-search-save-this-search");
        LetTheSearchRest(window);

        // A saved search's editor, as Save this search opens it: undrawn, built from the sheet.
        shell.NewSmartGroupCommand.Execute(null);
        WindowInput.Drain();
        Save(window, output, "18o-saved-search-editor");
        shell.CloseSmartGroupEditorCommand.Execute(null);
        WindowInput.Drain();

        bar.Run("tag:work git");
        WaitOutTheDropdown(window);
        Save(window, output, "18l-search-results-terms");

        bar.Run("no-such-item");
        WaitOutTheDropdown(window);
        Save(window, output, "18f-search-no-results");

        bar.Clear();

        // With one vault unlocked, the pill offers a choice only while a folder is in view: This folder or This vault.
        var place = shell.SelectedSidebarRow;
        shell.SelectedSidebarRow = shell.SidebarRows.OfType<FolderRow>().First();
        WindowInput.Drain();
        var (menu, drawn) = Menus.Open(window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "Scope"));
        WaitOutTheDropdown(window);
        Assert.False(bar.IsDropdownOpen, "18g: the dropdown stayed open under the scope menu");
        Assert.Equal([SearchScope.ThisFolder, SearchScope.ThisVault], bar.ScopeChoices.Select(choice => choice.Scope));
        Save(window, output, "18g-search-scope-menu");
        Save(drawn, output, "18g-search-scope-menu-popup");
        menu.Hide();
        WindowInput.Drain();
        Menus.WaitOutTheExit(menu);
        shell.SelectedSidebarRow = place;
        WindowInput.Drain();

        bar.Run("tag:work");
        WaitOutTheDropdown(window);
        WindowInput.Tap(window, window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "FilterButton"));
        Assert.True(bar.IsFilterOpen && !bar.IsDropdownOpen, "18h: the filter form is not open in the dropdown's place");
        Assert.Equal("work", bar.FormTag);
        Save(window, output, "18h-search-filter");
        bar.ShowsMoreOptions = true;
        WindowInput.Drain();
        Save(window, output, "18m-search-filter-more");
        bar.IsFilterOpen = false;
        bar.Clear();

        var width = window.Width;
        window.Width = 720 * InterfaceZoom.Factor;
        LetTheSearchRest(window);
        WindowInput.Tap(window, field);
        WindowInput.Leave(window);
        WaitOutTheDropdown(window);
        Save(window, output, "18j-search-720-focused");
        WindowInput.Type(window, "wor");
        WaitOutTheDropdown(window);
        Save(window, output, "18k-search-720-typing");
        bar.Clear();
        window.Width = width;
        LetTheSearchRest(window);
    }

    /// <summary>Takes the keyboard from the search, so it rests as it does once a person has clicked elsewhere, its dropdown gone.</summary>
    private static void LetTheSearchRest(Window window)
    {
        window.FocusManager?.Focus(null);
        WindowInput.Drain();
        WaitOutTheDropdown(window);
    }

    /// <summary>Lets the dropdown finish coming or going: its fade and the close after it run on the clock's real time, which forced ticks barely move.</summary>
    private static void WaitOutTheDropdown(Window window)
    {
        WindowInput.Drain();
        var view = window.GetVisualDescendants().OfType<SearchBarView>().Single();
        var bar = Assert.IsType<SearchBarViewModel>(view.DataContext);
        var dropdown = view.GetVisualDescendants().OfType<Popup>().Single(popup => popup.Name == "DropdownPopup");
        var panel = Assert.IsType<Border>(dropdown.Child);
        // Results cross-fade in as a search runs, so the list is waited out with the dropdown.
        bool Settled() => dropdown.IsOpen == bar.IsDropdownOpen && (!bar.IsDropdownOpen || panel.Opacity >= 1)
            && window.GetVisualDescendants().OfType<ListBox>().Where(list => list.Name == "Rows").All(list => list.Opacity >= 1);

        for (var tick = 0; tick < 40 && !Settled(); tick++)
        {
            // Idle in the dispatcher's own loop rather than sleeping, since only that loop runs the timer that closes the dropdown.
            var dispatcher = Avalonia.Threading.Dispatcher.UIThread;
            var frame = new Avalonia.Threading.DispatcherFrame();
            _ = Task.Delay(25).ContinueWith(_ => dispatcher.Post(() => frame.Continue = false), TaskScheduler.Default);
            dispatcher.PushFrame(frame);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            WindowInput.Drain();
        }

        Assert.True(Settled(), $"the search's dropdown did not settle: open {dropdown.IsOpen} while asked {bar.IsDropdownOpen}, at opacity {panel.Opacity}");
    }

    private static void DismissNotices(ShellViewModel shell)
    {
        foreach (var notice in shell.Toasts.Shown.Concat(shell.Toasts.Lost).ToList())
        {
            notice.CloseCommand.Execute(null);
        }
    }

    /// <summary>A vault with nothing in it, as a new person's first look at each place finds it.</summary>
    private static void DrawEmptyVault(DemoVault demo, string output)
    {
        var path = Path.Combine(demo.Home, "first.kdbx");
        File.Delete(path);

        using (var made = ClaimedVault.Create(path, _master))
        {
            made.Save();
        }

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
        }

        var emptyHome = Directory.CreateTempSubdirectory("keypaste-empty-home-").FullName;
        using var shell = new ShellViewModel(session, emptyHome, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());
        var window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();

        shell.Current = Destinations.Of(DestinationKind.Entries);
        Save(window, output, "60-empty-items");
        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        Save(window, output, "60-empty-projects");
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        Save(window, output, "60-agents-unavailable");
        shell.Current = Destinations.Of(DestinationKind.Log);
        Save(window, output, "60-empty-log");
        shell.Current = Destinations.Of(DestinationKind.Settings);
        Save(window, output, "60-empty-settings");

        using var authority = new AppAuthority(session, null, () => new Allowing());
        var noTools = new FakeTools(Path.Combine(emptyHome, "computer"));
        using (var connected = new ShellViewModel(authority.Session, emptyHome, authority, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker())
        {
            Tools = () => noTools.Connector(),
        })
        {
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = connected };
            connected.Current = Destinations.Of(DestinationKind.AgentActivity);
            Wait(Assert.IsType<AgentActivityViewModel>(connected.Content).Looking);
            WindowInput.Drain();
            Save(window, output, "60-empty-agents");
        }

        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };

        window.Width = 720;
        window.Height = 520;
        shell.Current = Destinations.Of(DestinationKind.Entries);
        Save(window, output, "60-empty-items-720");

        window.Width = _width;
        window.Height = _height;
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);

        session.Write(
            vault =>
            {
                vault.AddEntry(new VaultEntry { Title = "github", Password = "demo-gh-7Hq2x", GroupPath = "Work" });
                return true;
            },
            _ => true);
        entries.Reload();
        entries.Selected = entries.Rows[0];
        entries.DeleteCommand.Press();

        if (entries.IsConfirmingDelete)
        {
            entries.ConfirmDeleteCommand.Press();
        }

        Save(window, output, "60-first-delete-format");

        window.Close();
        Directory.Delete(emptyHome, recursive: true);
    }

    /// <summary>What the title bar says of the vault, the banners under it and the two countdowns.</summary>
    private static void DrawVaultStates(Window window, ShellViewModel shell, string vault, string output)
    {
        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = (EntriesViewModel)shell.Content!;
        entries.Selected = entries.Rows.First(row => row.Title == "github");

        void Words(string words, StatusTone tone)
        {
            SetDrawnState(shell, nameof(shell.VaultSaveWords), words);
            SetDrawnState(shell, nameof(shell.VaultStatusTone), tone);
        }

        Words("merging", StatusTone.Pending);
        Save(window, output, "61-title-merging");

        SetDrawnState(shell, nameof(shell.TookInAnotherSave), true);
        Words("updated 14:02", StatusTone.Ok);
        Save(window, output, "61-title-updated");
        SetDrawnState(shell, nameof(shell.TookInAnotherSave), false);

        Words("file unreadable", StatusTone.Danger);
        Save(window, output, "61-title-file-unreadable");

        Words("changed on disk", StatusTone.Danger);
        SetDrawnState(shell, nameof(shell.VaultChanged), UseText.ChangedElsewhere("acme.kdbx"));
        Save(window, output, "61-title-changed-on-disk");

        var width = window.Width;
        window.Width = 720;
        Save(window, output, "61-title-changed-on-disk-720");
        window.Width = width;

        SetDrawnState(shell, nameof(shell.VaultChanged), $"{MergeRefused("acme.kdbx")} Reloading failed: another program has the file open.");
        Save(window, output, "61-reload-banner-merge-refused");
        SetDrawnState(shell, nameof(shell.VaultChanged), null);

        Words("saved", StatusTone.Ok);
        SetDrawnState(shell, nameof(shell.Notice), "Merged another program's save. github's older copy is in its History.");
        Save(window, output, "61-merge-notice");

        var kept = new VaultBackup(Path.Combine("~", "vaults", "acme.kdbx.backups", "acme.20261214T193000Z.kept.kdbx"), DateTimeOffset.UnixEpoch) { KeptApart = true };
        var upgraded = new UnlockUpgrade(new Core.Upgrades.VaultUpgradeReport(14, 5, kept), RulesReset: 3);
        SetDrawnState(shell, nameof(shell.Notice), Keypaste.Desktop.Resources.UseText.Upgraded(upgraded));
        shell.UpgradeBackup = kept.Path;
        Save(window, output, "61-upgrade-notice");
        shell.UpgradeBackup = null;
        SetDrawnState(shell, nameof(shell.Notice), null);

        SetDrawnState(shell, nameof(shell.Countdown), "Locking in 28 seconds");
        Save(window, output, "61-title-idle-countdown");
        window.Width = 720;
        Save(window, output, "61-title-idle-countdown-720");
        window.Width = width;
        SetDrawnState(shell, nameof(shell.Countdown), string.Empty);

        Wait(entries.Detail!.CopyPasswordCommand.PressAsync());
        LetTheToastFadeIn();
        Save(window, output, "61-clipboard-countdown");
        shell.Clipboard.ClearNowCommand.Press();
        WindowInput.Drain();

        // An item's save refused while it is edited: what was typed stays, with the reason (213, 405).
        entries.Detail!.EditCommand.Press();
        entries.Detail.DraftUsername = "maya.ortiz@acme.dev";
        var letSavesThrough = RefuseSaves(vault);

        try
        {
            Wait(entries.Detail.SaveCommand.PressAsync());
        }
        finally
        {
            letSavesThrough();
        }

        WindowInput.Drain();
        Assert.True(entries.Detail.HasSaveProblem);
        Assert.True(entries.Detail.IsEditing);
        Save(window, output, "61-save-refused");
        entries.Detail.CancelCommand.Press();
        SetDrawnState(entries, nameof(EntriesViewModel.Error), null);
        WindowInput.Drain();
    }

    /// <summary>Settings' theme where it is offered, Learn more, toasts under the titlebar, the tight widths, the Items icon and the prompt without focus.</summary>
    private static void DrawPolish(DemoVault demo, string output)
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
        }

        using var search = TakenSearch(demo.Home);
        using var shell = new ShellViewModel(session, demo.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker()) { GlobalSearch = search };
        var window = new MainWindow { Width = _width * InterfaceZoom.Factor, Height = _height * InterfaceZoom.Factor };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();

        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        entries.Selected = entries.Rows.FirstOrDefault(row => row.Title == "github");
        shell.ShowToast("Saved github.", ToastTone.Success);
        shell.ShowToast("claude-code can no longer see github.", ToastTone.Information);
        Save(window, output, "50-toasts-under-the-titlebar");

        window.Width = 720 * InterfaceZoom.Factor;
        window.Height = 520 * InterfaceZoom.Factor;
        Save(window, output, "50b-toasts-720");
        shell.Toasts.Shown.ToList().ForEach(toast => toast.CloseCommand.Press());
        Save(window, output, "50c-items-rail-720");
        SaveMenu(window, "RailVault", output, "50c-rail-vault-menu");

        var agentsPlace = shell.FootPlaces.Single(place => place.Destination.Kind == DestinationKind.AgentActivity);
        foreach (var (state, live, refusing) in new[] { ("running", true, false), ("refusing", false, true), ("stopped", false, false) })
        {
            agentsPlace.DotLive = live;
            agentsPlace.DotDanger = refusing;
            Save(window, output, $"50d-rail-agents-{state}");
        }

        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        foreach (var width in new[] { 840, 900, 999 })
        {
            window.Width = width * InterfaceZoom.Factor;
            window.Height = 680 * InterfaceZoom.Factor;
            Save(window, output, $"51-env-{width}");
        }

        shell.Current = Destinations.Of(DestinationKind.Log);
        foreach (var width in new[] { 840, 900, 999 })
        {
            window.Width = width * InterfaceZoom.Factor;
            Save(window, output, $"52-log-{width}");
        }

        // What a person with macOS's or Windows' always-visible scroll bars gets, at the widths the tight treatment turns on.
        var app = Assert.IsType<App>(Application.Current);
        app.ScrollBarsAutoHide = false;
        try
        {
            window.Height = 480 * InterfaceZoom.Factor;
            foreach (var width in new[] { 840, 976, 1000 })
            {
                window.Width = width * InterfaceZoom.Factor;
                Save(window, output, $"52b-log-{width}-bars");
            }

            shell.Current = Destinations.Of(DestinationKind.EnvSets);
            foreach (var width in new[] { 840, 1000 })
            {
                window.Width = width * InterfaceZoom.Factor;
                Save(window, output, $"51b-env-{width}-bars");
            }
        }
        finally
        {
            app.ScrollBarsAutoHide = true;
        }

        window.Width = 1000 * InterfaceZoom.Factor;
        window.Height = 680 * InterfaceZoom.Factor;
        Save(window, output, "51-env-1000");
        shell.Current = Destinations.Of(DestinationKind.Log);
        Save(window, output, "52-log-1000");

        window.Width = _width * InterfaceZoom.Factor;
        window.Height = _height * InterfaceZoom.Factor;
        shell.Current = Destinations.Of(DestinationKind.Settings);
        Save(window, output, "53-settings");

        foreach (var (make, name) in new (Func<PromptWindow>, string)[]
        {
            (() => new ApprovalWindow(new ApprovalViewModel(ApprovalPrompt.For("claude-code", new EntryName("env/ci", "DEPLOY_KEY"), "password", "deploying", "work laptop"))), "55-approval-inactive"),
        })
        {
            var prompt = make();
            ((PromptViewModel)prompt.DataContext!).Tick(TimeSpan.FromSeconds(28));
            prompt.ShowActivated = false;
            prompt.Show();
            Save(prompt, output, name);
            prompt.Close();
        }
    }

    /// <summary>A drag's highlight on each surface that takes one, the rail's included, and what a file the system names says.</summary>
    private static void DrawDrops(DemoVault demo, string output)
    {
        var export = Path.Combine(demo.Home, "bitwarden-export.json");
        File.WriteAllText(export, """{"encrypted":false,"folders":[],"items":[{"type":1,"name":"a","login":{"username":"u","password":"p"}}]}""");
        var photo = Path.Combine(demo.Home, "passport scan.png");
        File.WriteAllText(photo, "not much");
        var env = Path.Combine(demo.Home, ".env");
        File.WriteAllText(env, "ADDED=value\n");
        var other = Path.Combine(demo.Home, "other.kdbx");

        if (!File.Exists(other))
        {
            using var made = ClaimedVault.Create(other, _master);
            made.Save();
        }

        Core.Recent.RecentVaults.Save(KeypasteHome.RecentPath(demo.Home), [new Core.Recent.RecentVault(demo.Path, AppClock.Start)]);

        using (var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start)))
        using (var unlock = new UnlockViewModel(session, demo.Home, new FakeVaultFilePicker(), () => { }))
        {
            var view = new UnlockView { DataContext = unlock };
            var window = Show(view);
            using var vaultFile = WindowDrag.Files(other);
            WindowDrag.Over(window, WindowDrag.Centre(window, view), vaultFile);
            Save(window, output, "d0-unlock-drop");
            WindowDrag.Drop(window, WindowDrag.Centre(window, view), vaultFile);
            Save(window, output, "d1-unlock-dropped");
            unlock.Type('x');
            unlock.TakeHanded(demo.Path);
            Save(window, output, "d2-unlock-handed-left");
            unlock.ClearPassword();
            unlock.Forget(other);
            unlock.TakeHanded(other);
            Save(window, output, "d3-unlock-handed-new");
            window.Close();
        }

        using var opened = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), TimeSpan.FromHours(8), demo.Home);

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, opened.TryUnlock(demo.Path, master.Value));
        }

        using var shell = new ShellViewModel(opened, demo.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start));
        var shellView = new ShellView { DataContext = shell };
        var main = Show(shellView);
        main.Width = _width * InterfaceZoom.Factor;
        WindowInput.Drain();
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);
        var content = shellView.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ContentArea");

        using (var exportFile = WindowDrag.Files(export))
        {
            WindowDrag.Over(main, WindowDrag.Centre(main, content), exportFile);
            Save(main, output, "d4-items-import-drop");
        }

        entries.Selected = entries.Rows.First(row => row.Title == "github");
        WindowInput.Drain();

        using (var photoFile = WindowDrag.Files(photo))
        {
            WindowDrag.Over(main, WindowDrag.Centre(main, content), photoFile);
            Save(main, output, "d5-items-attach-drop");
        }

        using (var envFile = WindowDrag.Files(env))
        {
            WindowDrag.Over(main, WindowDrag.Centre(main, content), envFile);
            Save(main, output, "d6-items-env-drop");
        }

        shell.AskOpenHanded(other, () => { });
        Save(main, output, "d8-handed-ask");
        shell.KeepVaultCommand.Press();

        main.Width = 720 * InterfaceZoom.Factor;
        WindowInput.Drain();
        Save(main, output, "d9-narrow-before");
        main.Close();
    }

    /// <summary>Items and the tallest prompt at the largest zoom on a 1366×768 screen, at 100% and at Windows' 150%, whose working areas hold less than the zoomed minimum window.</summary>
    private static void DrawSmallScreens(DemoVault demo, string output)
    {
        if (InterfaceZoom.Percent < 200)
        {
            return;
        }

        foreach (var (name, area) in new[] { ("1366x768", new ScreenArea(new PixelRect(0, 0, 1366, 728), 1)), ("1366x768-at-150", new ScreenArea(new PixelRect(0, 0, 1366, 720), 1.5)) })
        {
            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), TimeSpan.FromHours(8), demo.Home);

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
            }

            using var shell = new ShellViewModel(session, demo.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start));
            var window = Show(new ShellView { DataContext = shell });
            window.MinWidth = 0;
            window.MinHeight = 0;
            window.Width = area.Size.Width;
            window.Height = area.Size.Height;
            Save(window, output, $"s-items-on-{name}");
            window.Close();

            var run = new RunApprovalWindow(new RunApprovalViewModel(LongRun())) { OpensOn = () => area };
            DrawWindow(run, output, $"s-run-approval-on-{name}");
        }
    }

    private static RunPrompt LongRun() => new()
    {
        Client = "claude-code",
        Label = "work laptop",
        Reason = string.Concat(Enumerable.Repeat("Run the pending database migration for the api service before the deploy. ", 20)),
        ReasonWasTruncated = false,
        ReasonWasAltered = false,
        Program = "/usr/local/bin/npm",
        Command = "npm run migrate",
        Directory = "/home/maya/acme/api",
        Project = "acme-api",
        Profile = "dev",
        Variables = [new("DATABASE_URL", "env/acme-api/.env", "DATABASE_URL"), new("STRIPE_SECRET_KEY", "env/acme-api/.env", "STRIPE_SECRET_KEY")],
    };

    /// <summary>A vault that also needs a YubiKey: the unlock screen offering it, waiting for a touch, a save waiting for one, and adding one in Settings.</summary>
    private static void DrawHardwareKey(string output)
    {
        var home = Directory.CreateTempSubdirectory("keypaste-screens-yubikey-").FullName;
        var path = Path.Combine(home, "acme.kdbx");
        var device = new Core.Tests.HardwareKeys.SoftwareYubiKey(new byte[20]);

        try
        {
            using (var key = new Core.HardwareKeys.HardwareKey(device, 2))
            using (var vault = ClaimedVault.CreateWith(path, _master, null, key))
            {
                vault.AddEntry(new VaultEntry { Title = "github", Password = "demo-gh-7Hq2x", GroupPath = "Work" });
                vault.Save();
            }

            Core.Recent.RecentVaults.Save(
                KeypasteHome.RecentPath(home), [new Core.Recent.RecentVault(path, AppClock.Start, null, 2)]);

            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: home, hardwareKeys: device);
            using (var unlock = new UnlockViewModel(session, home, new FakeVaultFilePicker(), () => { }, UiThread.Post))
            {
                var window = Show(new UnlockView { DataContext = unlock });
                foreach (var c in "hunter22")
                {
                    unlock.Type(c);
                }

                Save(window, output, "70-yubikey-unlock");

                device.NeverTouched = true;
                var unlocking = unlock.UnlockAsync();
                Eventually.Holds(() => { WindowInput.Drain(); return unlock.IsWaitingForTouch; }, TimeSpan.FromSeconds(10), "the unlock never waited for a touch");

                Save(window, output, "71-yubikey-touch");
                unlock.CancelTouchCommand.Press();
                Wait(unlocking);
                window.Close();
            }

            Core.Recent.RecentVaults.Save(
                KeypasteHome.RecentPath(home), [new Core.Recent.RecentVault(path, AppClock.Start)]);

            using (var unlock = new UnlockViewModel(session, home, new FakeVaultFilePicker(), () => { }))
            {
                var window = Show(new UnlockView { DataContext = unlock });
                Save(window, output, "70b-lock-more-options");
                window.Close();
            }

            device.NeverTouched = false;
            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value, null, 2));
            }

            using var shell = new ShellViewModel(session, home, null, clipboard: new FakeClipboard(), post: UiThread.Post);
            var shellWindow = Show(new ShellView { DataContext = shell });

            device.NeverTouched = true;
            var vaultOpen = session.Unlocked!;
            vaultOpen.AddEntry(new VaultEntry { Title = "stripe", Password = "demo-sk", GroupPath = "Work" });
            var saving = Task.Run(vaultOpen.Save);
            Eventually.Holds(() => { WindowInput.Drain(); return shell.IsWaitingForTouch; }, TimeSpan.FromSeconds(10), "the save never waited for a touch");

            Save(shellWindow, output, "72-yubikey-save-touch");
            shell.CancelTouchCommand.Press();
            Assert.ThrowsAny<VaultException>(() => Wait(saving));
            shellWindow.Close();
            device.NeverTouched = false;

            using var settings = new SettingsViewModel(session, home, new DesktopPreferences(home), new FakeVaultFilePicker());
            foreach (var c in _master)
            {
                settings.Access.TypeCurrent(c);
            }

            settings.Access.AttachHardwareKey = true;
            settings.Access.NewSlotOne = true;
            settings.Access.ReviewCommand.Press();
            var settingsWindow = Show(new SettingsView { DataContext = settings });
            settingsWindow.Height = 1900;
            Save(settingsWindow, output, "73-yubikey-settings");
            SetDrawnState(settings.Access, nameof(settings.Access.Busy), true);
            Save(settingsWindow, output, "73b-vault-access-changing");
            SetDrawnState(settings.Access, nameof(settings.Access.Busy), false);
            settingsWindow.Close();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    /// <summary>
    /// Agents with what a working session holds: two agents attached over the app's own endpoint whose
    /// requests a person allowed for an hour, a request still waiting at the prompt, the AI tools found on a
    /// computer of the test's own and settings; then the page in a wide and a narrow window, a row's
    /// Settings open, and a tool's Connect pane while a request waits and while none does.
    /// </summary>
    internal static async Task DrawAgents(string output)
    {
        using var demo = new DemoVault();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, TimeSpan.FromHours(8), demo.Home);
        var allowing = new Allowing();
        using var authority = new AppAuthority(session, null, () => allowing);

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(demo.Path, master.Value));
        }

        var serving = Assert.IsType<AuthorityStatus.Serving>(authority.Status);
        await using var claude = await AgentAsync(serving, demo.Path, new Core.Ipc.AttachClient("claude", "2.0", "claude-code"));
        // zed is a bridge set up by hand under a name no AI tool found here uses, so it is an agent row of its own.
        await using var zed = await AgentAsync(serving, demo.Path, new Core.Ipc.AttachClient("zed", "0.160", "zed"));
        await AskAsync(claude, serving, demo.Path, "claude-code", ItemPath(_apiHome), "DATABASE_URL");
        await AskAsync(claude, serving, demo.Path, "claude-code", ItemPath(_apiHome), "STRIPE_SECRET_KEY");
        clock.Advance(TimeSpan.FromMinutes(18));
        await AskAsync(zed, serving, demo.Path, "zed", Allowing.HeldEntry, "NEXT_PUBLIC_API");
        var waiting = AskAsync(zed, serving, demo.Path, "zed", Allowing.HeldEntry, Allowing.HeldField);
        await WaitUntilAsync(() => authority.Activity.Waiting.Count == 1);

        // Claude Code was connected before All vaults, so its registration pins two vaults, which its Vaults row names.
        var tools = new FakeTools(Path.Combine(demo.Home, "computer"))
            .ClaudeCode(connected: true, "mcp", "--vault", Path.Combine(demo.Home, "acme.kdbx"), "--vault", Path.Combine(demo.Home, "personal.kdbx"), "--client-label", "claude-code")
            .Cursor(connected: false)
            .GeminiUnreadable();
        using var browsers = new TempBrowserHosts();
        browsers.Profile(Core.Browser.HostBrowser.Chrome, withExtension: true);
        browsers.Profile(Core.Browser.HostBrowser.Edge, withExtension: false);
        browsers.Hosts().TurnOn(Core.Browser.HostBrowser.Chrome);
        browsers.PlantOther(Core.Browser.HostBrowser.Firefox, "/opt/other/host");
        using var shell = new ShellViewModel(authority.Session, demo.Home, authority, clipboard: new FakeClipboard(), clock: clock, post: UiThread.Post)
        {
            Tools = () => tools.Connector(),
            BrowserHosts = browsers.Setup,
        };
        var window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();

        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        var agents = Assert.IsType<AgentActivityViewModel>(shell.Content);
        await agents.Looking;
        WindowInput.Drain();
        Save(window, output, "20-agents");

        SetDrawnState(agents, nameof(agents.IsLooking), true);
        Save(window, output, "20a-agents-looking");
        SetDrawnState(agents, nameof(agents.IsLooking), false);

        SetDrawnState(agents, nameof(agents.ClientsProblem), $"{System.IO.Path.Combine(KeypasteHome.AgentsDirectory(demo.Home), "4f1c2a9e7b3d5a60.toml")}: line 3: [[client]] is not a section keypaste reads here. Every agent request is refused until it is fixed; deleting it asks about every value again.");
        Save(window, output, "20b-agents-clients-unreadable");
        SetDrawnState(agents, nameof(agents.ClientsProblem), string.Empty);

        window.Height = 1500;
        Save(window, output, "21-agents-full");

        window.Width = 1920;
        window.Height = 1100;
        Save(window, output, "25-agents-wide");
        window.Width = 960;
        Save(window, output, "29-agents-narrow");
        window.Width = 720;
        window.Height = 520;
        Save(window, output, "29b-agents-720");
        window.Height = 1100;
        window.Width = _width;
        window.Height = 1500;

        var claudeRow = agents.Rows.Single(row => row.Key == "claude-code");
        claudeRow.IsOpen = true;
        Save(window, output, "27-agents-settings-open");
        window.Width = 960;
        Save(window, output, "27-agents-settings-narrow");
        window.Width = _width;

        // A connected tool's rules start with Vaults, naming the vaults its registration pins.
        agents.Open(claudeRow);
        Save(window, output, "27b-agents-tool-vaults");

        // Vaults' Change…: Only these with the vaults the registration pins ticked. This home is not the machine's usual one, so All
        // vaults says why it can't be chosen, and several vaults can't be pinned until one is unticked.
        agents.ChangeReachCommand.Press(claudeRow);
        await agents.Opening;
        Save(window, output, "24d-agents-vaults-change");
        agents.Connection!.Vaults[^1].IsChosen = false;
        await agents.Connection.Choosing;
        Save(window, output, "24e-agents-vaults-one");
        agents.CloseSheetCommand.Execute(null);

        claudeRow.IsOpen = false;
        agents.ConnectCommand.Press(agents.Rows.Single(row => row.Key == "cursor"));
        await agents.Opening;
        Save(window, output, "24-agents-connect");
        var connecting = agents.Connection!;
        DrawCheckResults(window, output, connecting);

        // With nothing waiting, the open pane's Connect action is the frame's one amber.
        await zed.DisposeAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => waiting);
        await WaitUntilAsync(() => authority.Activity.Waiting.Count == 0);
        agents.Refresh();
        Save(window, output, "28-agents-quiet");

        // 426b: Disconnect in DESIGN's Confirmation form, the tool's own command named exactly, Cancel the default.
        agents.CloseSheetCommand.Execute(null);
        window.Height = _height;
        agents.DisconnectCommand.Press(claudeRow);
        await agents.Opening;
        await agents.Connection!.Choosing;
        Save(window, output, "24f-agents-disconnect");
        agents.CloseSheetCommand.Execute(null);

        // App 01 with access: Claude Code's Always allow lasts until the vault locks, so the access strip names it at the window's foot.
        allowing.AlwaysAllows = true;
        await AskAsync(claude, serving, demo.Path, "claude-code", ItemPath(_apiHome), "DATABASE_URL");
        allowing.AlwaysAllows = false;
        await WaitUntilAsync(() =>
        {
            WindowInput.Drain();
            return shell.AccessStrip.IsShown;
        });
        shell.Current = Destinations.Of(DestinationKind.Entries);
        var withAccess = Assert.IsType<EntriesViewModel>(shell.Content);
        withAccess.Selected = withAccess.Rows.First(row => row.Title == _apiHome.Title);
        window.Height = _height;
        Save(window, output, "10a-secrets-access-strip");

        window.Height = _height;
        TestAccount.SignIn(demo.Home);
        shell.Current = Destinations.Of(DestinationKind.Settings);
        var settingsScreen = Assert.IsType<SettingsViewModel>(shell.Content);
        settingsScreen.Section = SettingsSectionChoice.Browser;
        var browserFill = settingsScreen.BrowserFill!;
        // A pairing's extension as new as keypaste expects, one older, and one too old to say its version (S-0007g).
        var pairing = new PairingItem("work laptop", Core.Browser.BrowserIdentity.ChromeWebStore, "used 2 days ago", "extension 1.0.3", string.Empty, canUpdate: false);
        var behind = new PairingItem("studio", Core.Browser.BrowserIdentity.EdgeAddOns, "used 3 hours ago", "extension 1.0.2", "keypaste expects extension 1.0.3 or later.", canUpdate: true);
        var older = new PairingItem("home", Core.Browser.BrowserIdentity.FirefoxAddOns, "used 5 days ago", "old extension", "Its extension is older than 1.0.3, which first says its version. keypaste expects extension 1.0.3 or later.", canUpdate: true);
        SetDrawnState(browserFill, nameof(browserFill.Rows), new[] { pairing, behind, older });
        WindowInput.Drain();
        foreach (var toast in shell.Toasts.Shown.ToList())
        {
            toast.CloseCommand.Press();
        }

        var pairings = window.GetVisualDescendants().OfType<ItemsControl>().Single(list => list.Name == "PairingsList" && list.IsEffectivelyVisible);
        Assert.Equal(browserFill.Rows.Count, pairings.ItemCount);
        var scroller = pairings.GetVisualAncestors().OfType<ScrollViewer>().First();
        scroller.Offset = new Vector(0, scroller.Offset.Y + pairings.TranslatePoint(default, scroller)!.Value.Y - 160);
        WindowInput.Drain();
        pairing.IsConfirmingRemove = true;
        Save(window, output, "04-settings-browser-fill-remove");
        pairing.IsConfirmingRemove = false;
        WindowInput.Drain();
        SetDrawnState(browserFill, nameof(browserFill.Message), UseText.UpdateExtensionAt("edge://extensions"));
        Save(window, output, "04-settings-browser-fill-update");
        SetDrawnState(browserFill, nameof(browserFill.Message), string.Empty);
        WindowInput.Drain();
        scroller.Offset = default;
        WindowInput.Drain();
        Save(window, output, "04-settings-browser");
        var browserHosts = settingsScreen.BrowserHosts!;
        if (browserHosts.Rows.FirstOrDefault(row => row.Name.Contains("Firefox", StringComparison.Ordinal)) is { } other)
        {
            browserHosts.ChangeCommand.Execute(other);
            WindowInput.Drain();
            Save(window, output, "04-settings-browser-replace");
            other.IsConfirmingReplace = false;
        }

        scroller.Offset = new Vector(0, scroller.Extent.Height);
        WindowInput.Drain();
        Save(window, output, "04-settings-browser-allowances");

        settingsScreen.Section = SettingsSectionChoice.General;
        WindowInput.Drain();
        Save(window, output, "04-settings-general");
        // General's Accessibility section, scrolled to the top of the pane (151a).
        var accessibility = window.GetVisualDescendants().OfType<StackPanel>().First(panel => panel.Name == "AccessibilitySection");
        var generalScroller = accessibility.GetVisualAncestors().OfType<ScrollViewer>().First();
        generalScroller.Offset = new Vector(0, generalScroller.Offset.Y + accessibility.TranslatePoint(default, generalScroller)!.Value.Y - 24);
        WindowInput.Drain();
        Save(window, output, "04-settings-accessibility");
        generalScroller.Offset = default;
        WindowInput.Drain();
        settingsScreen.Section = SettingsSectionChoice.ThisVault;
        WindowInput.Drain();
        Save(window, output, "04-settings-this-vault");
        settingsScreen.Access.ChangeMethodCommand.Execute(UnlockMethod.Password);
        WindowInput.Drain();
        Save(window, output, "04-settings-this-vault-change");
        settingsScreen.Access.CloseFormCommand.Execute(null);
        settingsScreen.Section = SettingsSectionChoice.LockingAndPrivacy;
        WindowInput.Drain();
        Save(window, output, "04-settings-locking-and-privacy");
        settingsScreen.Section = SettingsSectionChoice.About;
        WindowInput.Drain();
        Save(window, output, "04-settings-about");
        settingsScreen.Section = SettingsSectionChoice.Account;
        WindowInput.Drain();
        Save(window, output, "04-settings-account");

        // Signed out, the link sent: the sign-in sheet over Settings (121).
        var account = settingsScreen.Account!;
        SetDrawnState(account, nameof(AccountViewModel.IsSignedIn), false);
        SetDrawnState(account.SignIn, nameof(AccountSignInViewModel.WaitingText), "We sent a link to sam@acme.dev. Open it on this computer, or type the code its page shows.");
        SetDrawnState(account.SignIn, nameof(AccountSignInViewModel.IsWaiting), true);
        WindowInput.Drain();
        Save(window, output, "04-settings-account-signing-in");
        SetDrawnState(account.SignIn, nameof(AccountSignInViewModel.IsWaiting), false);
        SetDrawnState(account, nameof(AccountViewModel.IsSignedIn), true);
        WindowInput.Drain();

        // Agents: the Connect sheet, then an agent's rules with Per type… open.
        shell.Current = Destinations.Of(DestinationKind.AgentActivity);
        WindowInput.Drain();
        var agentsScreen = Assert.IsType<AgentActivityViewModel>(shell.Content);
        agentsScreen.StartConnectCommand.Execute(null);
        WindowInput.Drain();
        Save(window, output, "02-agents-connections-manual");
        agentsScreen.CloseSheetCommand.Execute(null);

        if (agentsScreen.Rows.FirstOrDefault(row => row.HasSettings) is { } named)
        {
            agentsScreen.Choose(named);
            WindowInput.Drain();
            named.Settings!.PerKindOpen = true;
            WindowInput.Drain();
            Save(window, output, "02-agents-tab");
        }

        window.Close();
    }

    private static Task WaitUntilAsync(Func<bool> condition) =>
        Eventually.HoldsAsync(condition, TimeSpan.FromSeconds(10), "the condition never held");

    private static async Task<Core.Ipc.ApproverClient> AgentAsync(AuthorityStatus.Serving serving, string vault, Core.Ipc.AttachClient identity)
    {
        var client = await Core.Ipc.ApproverClient.TryConnectAsync(serving.Endpoint, TimeSpan.FromSeconds(10), CancellationToken.None);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new Core.Ipc.AttachRequest(vault) { Client = identity }, CancellationToken.None))!.Attached);
        return client;
    }

    private static string ItemPath(EntryName item) => item.GroupPath + "/" + item.Title;

    private static async Task AskAsync(Core.Ipc.ApproverClient client, AuthorityStatus.Serving serving, string vault, string label, string entry, string field)
    {
        var reply = await client.RequestAsync(
            new CredentialRequest
            {
                Entry = entry,
                Field = field,
                Reason = "run the api tests",
                Exposure = ["env/**"],
                ClientName = label,
                ClientLabel = label,
                Vault = vault,
                Session = serving.Session,
            },
            CancellationToken.None);
        Assert.True(reply?.Value is not null, $"{label} asked for {entry} › {field} and got {reply?.ToString() ?? "no reply"}: {reply?.Reason}");
    }

    /// <summary>Allows every request but one, which it leaves waiting until the session ends.</summary>
    private sealed class Allowing : IApprovalChannel
    {
        internal static readonly string HeldEntry = ItemPath(ProjectVariables.Home("acme-web"));
        internal const string HeldField = "VERCEL_TOKEN";

        /// <summary>Whether a prompt that offers Always allow is answered with it.</summary>
        internal bool AlwaysAllows { get; set; }

        public async ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            if (prompt.Entry == HeldEntry && prompt.Field == HeldField)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return AlwaysAllows && prompt.OffersAlways ? ApprovalAnswer.AlwaysAllowed : ApprovalAnswer.ApprovedOnce;
        }
    }

    /// <summary>
    /// The main window as Windows and Linux draw its title bar: New and Lock at the left, the ≡ app menu before the window controls, which
    /// Avalonia draws there as Windows' caption buttons or GNOME's circles, the first-close sheet over the window, and the sheet on macOS.
    /// </summary>
    private static void DrawTitleBars(DemoVault demo, string output)
    {
        var was = DrawnSystem.Current;

        try
        {
            foreach (var (system, name, style) in new (DesktopSystem, string, Avalonia.Styling.IStyle)[]
            {
                (DesktopSystem.Windows, "10w-secrets-windows", WindowsCaptionButtons.FullHeight()),
                (DesktopSystem.Linux, "10l-secrets-linux", LinuxCaptionButtons.Circles()),
                (DesktopSystem.MacOS, "10m-secrets-macos", new Avalonia.Styling.Styles()),
            })
            {
                DrawnSystem.Current = system;
                Application.Current!.Styles.Add(style);

                try
                {
                    var clock = new ManualClock(AppClock.Start);
                    using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: demo.Home);

                    using (var master = TempVault.Secret(_master))
                    {
                        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
                    }

                    using var shell = new ShellViewModel(session, demo.Home, authority: null, clipboard: new FakeClipboard(), clock: clock);
                    var window = new MainWindow { Width = _width * InterfaceZoom.Factor, Height = _height * InterfaceZoom.Factor };
                    window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };

                    if (system != DesktopSystem.MacOS)
                    {
                        window.UseMenuButton(new MenuFlyout());
                    }

                    window.Show();
                    shell.Current = Destinations.Of(DestinationKind.Entries);
                    var entries = Assert.IsType<EntriesViewModel>(shell.Content);
                    entries.Selected = entries.Rows.First(row => row.Title == "github");

                    if (system != DesktopSystem.MacOS)
                    {
                        DrawnDecorations.Show(window, InterfaceZoom.Factor);
                        Save(window, output, name);
                    }

                    window.AskFirstClose(keepRunning: true, _ => { });
                    WindowInput.Drain();
                    Save(window, output, $"{name}-first-close");
                    window.Close();
                }
                finally
                {
                    Application.Current!.Styles.Remove(style);
                }
            }
        }
        finally
        {
            DrawnSystem.Current = was;
        }
    }

    /// <summary>Gives the keyboard back to the item list at its selected row, or to the Back that replaces the list in a narrow window.</summary>
    /// <remarks>The selected row is the one the list keeps drawn however far it scrolled; its first row may not be.</remarks>
    private static void FocusTheList(Window window)
    {
        var rows = window.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "Rows");

        // A list draws only the rows in view, so the selected one is brought into view before its row is asked for.
        if (rows.IsEffectivelyVisible && rows.SelectedItem is { } chosen)
        {
            rows.ScrollIntoView(chosen);
            WindowInput.Drain();
        }

        Control? target = rows.IsEffectivelyVisible
            ? rows.SelectedItem is { } item ? rows.ContainerFromItem(item) : null
            : window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.Name == "BackToList" && button.IsEffectivelyVisible);
        Assert.True(target is not null, $"neither the item list's selected row nor its Back is drawn (list on show: {rows.IsEffectivelyVisible}, chosen: {rows.SelectedItem}, rows realized: {rows.GetRealizedContainers().Count()})");
        target.Focus();
        WindowInput.Drain();
    }

    /// <summary>Presses the Back an open item has where it takes the list's place, as a person does to reach the list's own header.</summary>
    private static void BackToTheList(Window window)
    {
        window.GetVisualDescendants().OfType<Button>().SingleOrDefault(button => button.Name == "BackToList" && button.IsEffectivelyVisible)?.Command!.Execute(null);
        WindowInput.Drain();
    }

    /// <summary>The Secrets screen in its states: a login, a project's home entry, its menu, the new-entry form, history, and the default window.</summary>
    private static void DrawSecrets(DemoVault demo, string output)
    {
        using (var vault = ClaimedVault.Open(demo.Path, _master))
        {
            vault.UpdateEntry(new VaultEntry { Title = "github", Username = "maya@acme.dev", Password = "demo-gh-rotated-9Qk", Url = "https://github.com", Notes = "Recovery codes are in the safe.", GroupPath = "Work" });

            vault.Save();
        }

        // A live authority and this vault's audit lines, so the rows' dots and the Agents card
        // are read the way the app reads them.
        var clock = new ManualClock(AppClock.Start);
#pragma warning disable CA2000 // The authority owns and disposes its session.
        using var authority = new AppAuthority(new AppVaultSession(CheapKeyDerivation.Policy, clock, home: demo.Home), null, () => new Session.NobodyToAsk());
#pragma warning restore CA2000

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, authority.Session.TryUnlock(demo.Path, master.Value));
        }

        var vaultKey = authority.Session.Identity!.Key;
        Granted(demo.Home, clock, _apiHome, "claude-code", vaultKey, TimeSpan.FromMinutes(4));
        Granted(demo.Home, clock, _apiHome, "cursor", vaultKey, TimeSpan.FromMinutes(52));
        Granted(demo.Home, clock, _openAi, "cursor", vaultKey, TimeSpan.FromMinutes(70));
        Granted(demo.Home, clock, new EntryName("env/acme-api", ".env.staging"), "claude-code", vaultKey, TimeSpan.FromHours(3));
        Granted(demo.Home, clock, new EntryName("Work", "github"), "claude-code", vaultKey, TimeSpan.FromDays(2));

        var clipboard = new FakeClipboard();
        using var shell = new ShellViewModel(authority.Session, demo.Home, authority, clipboard: clipboard, clock: clock);
        var window = new MainWindow { Width = _width, Height = _height };
        var commands = new AppCommands(new AppCommandHost { Session = authority.Session, Shell = () => shell, Unlock = () => null, Window = () => window });
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell, Commands = commands };
        window.Show();

        shell.Current = Destinations.Of(DestinationKind.Entries);
        var entries = Assert.IsType<EntriesViewModel>(shell.Content);

        entries.Selected = entries.Rows.First(row => row.Title == "github");
        Save(window, output, "10-secrets-login");
        DrawRevealed(window, output, "CurrentPassword", "10b-secrets-login-revealed");
        PressValue(window, "CopyPasswordValue");
        Save(window, output, "10c-secrets-login-copied");
        shell.Clipboard.ClearNowCommand.Execute(null);
        WindowInput.Drain();

        entries.Selected = entries.Rows.First(row => row.Name == _apiHome);
        Save(window, output, "11-secrets-home-entry");
        var field = window.GetVisualDescendants().OfType<CopyableValue>().First(value => value.Name == "CopyFieldValue" && value.IsEffectivelyVisible);
        var fieldValue = field.GetVisualDescendants().OfType<RevealedValue>().Single();
        fieldValue.BeginReveal();
        Save(window, output, "11b-secrets-field-revealed");
        fieldValue.EndReveal();
        field.RaiseEvent(new ContextRequestedEventArgs());
        Save(window, output, "11a-secrets-field-menu");
        var opened = (MenuFlyout)FlyoutBase.GetAttachedFlyout(field)!;
        Save(TopLevel.GetTopLevel(opened.Items.OfType<MenuItem>().First())!, output, "11a-secrets-field-menu-popup");
        opened.Hide();
        WindowInput.Drain();
        window.Width = 720 * InterfaceZoom.Factor;
        WindowInput.Drain();
        field.RaiseEvent(new ContextRequestedEventArgs());
        Save(window, output, "11c-secrets-field-menu-720");
        FlyoutBase.GetAttachedFlyout(field)!.Hide();
        WindowInput.Drain();
        window.Width = _width;

        WindowInput.Drain();
        SaveMenu(window, "EntryMenu", output, "12-secrets-menu");
        // ⋯ › Move to…'s popover, its query empty (312).
        entries.BeginMoveCommand.Execute(null);
        WindowInput.Drain();
        Save(window, output, "12j-secrets-move-popover");
        entries.CloseMoveCommand.Execute(null);
        window.Width = 720 * InterfaceZoom.Factor;
        WindowInput.Drain();
        entries.BeginMoveCommand.Execute(null);
        WindowInput.Drain();
        Save(window, output, "12l-secrets-move-popover-720");
        entries.CloseMoveCommand.Execute(null);
        window.Width = _width;
        WindowInput.Drain();
        // The title bar's New pointed at, and its menu open.
        WindowInput.Hover(window, window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "NewButton"));
        Save(window, output, "13i0-items-new-face-hover");
        WindowInput.Leave(window);
        SaveMenu(window, "NewButton", output, "13i-items-add-menu");

        // The All kinds menu in the list header, which Back brings out where the open item takes the list's place.
        var openItem = entries.Selected;
        BackToTheList(window);
        SaveMenu(window, "KindMenu", output, "17f-items-all-kinds-menu");

        // The list header's order menu (413).
        SaveMenu(window, "SortMenu", output, "17h-items-sort-menu");
        entries.Selected = openItem;
        WindowInput.Drain();

        // The list's chosen row holding the keyboard, with its focus ring (151b).
        FocusTheList(window);
        Save(window, output, "06-focus-list");

        entries.BeginAddOfKindCommand.Press(ItemTemplate.Login);
        Save(window, output, "13-secrets-new");
        var newItemWidth = window.Width;
        window.Width = 720 * InterfaceZoom.Factor;
        Save(window, output, "13d-secrets-new-720");
        window.Width = newItemWidth;

        // The username box completes the best username the vault already uses in grey, and Down lists the others.
        var usernameBox = window.GetVisualDescendants().OfType<UsernameBox>().Single(box => box.Name == "NewEntryUsername");
        usernameBox.GetVisualDescendants().OfType<TextBox>().First().Focus(NavigationMethod.Tab);
        var used = authority.Session.Unlocked!.ReadUsernameUses().Keys.Order(StringComparer.Ordinal).First();
        entries.NewItem!.Username = used[..Math.Min(3, used.Length - 1)];
        Save(window, output, "13h-secrets-new-username-typeahead");
        usernameBox.GetVisualDescendants().OfType<TextBox>().First().RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        Save(window, output, "13h-secrets-new-username-suggestions");
        if (usernameBox.GetVisualDescendants().OfType<Popup>().FirstOrDefault()?.Child is { } suggestions && TopLevel.GetTopLevel(suggestions) is { } suggestionsPopup)
        {
            Save(suggestionsPopup, output, "13h-secrets-new-username-suggestions-popup");
        }

        usernameBox.IsDropDownOpen = false;
        entries.NewItem.Username = string.Empty;

        window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "NewEntryGenerate" && button.IsEffectivelyVisible).Focus();
        entries.NewItem!.OpenGeneratorCommand.Execute(null);
        LetThePopoverSettle();
        Save(window, output, "13f-secrets-new-generator");
        window.Width = 720 * InterfaceZoom.Factor;
        Save(window, output, "13g-secrets-new-generator-720");
        window.Width = newItemWidth;
        entries.NewItem.CloseGeneratorCommand.Execute(null);
        LetThePopoverSettle();

        // A login with one custom field added, as the target draws it.
        entries.NewItem.AddFieldCommand.Execute(null);
        entries.NewItem.CustomFields[^1].Name = "Region";
        entries.NewItem.CustomFields[^1].Value = "us-east-1";
        Save(window, output, "13l-items-new-login-custom-field");

        // Several KEY=value lines pasted into a field with no name, as New item and Edit both review them (A10).
        clipboard.Plant("GITHUB_TOKEN=ghp_8sK2xQ7vTn4LmP0wRb9Z\nNEXT_PUBLIC_ANALYTICS_COLLECTOR_ENDPOINT=https://collector.staging.example.com/v2/events\nDEBUG=true");
        entries.NewItem.AddFieldCommand.Execute(null);
        _ = entries.NewItem.CustomFields[^1].Secret.PasteAt(0);
        WindowInput.Drain();
        Assert.True(entries.NewItem.CustomFields[^1].Paste.IsOffered);
        Save(window, output, "13p-items-new-login-pasted-lines");
        entries.CancelAddCommand.Press();

        entries.BeginAddOfKindCommand.Press(ItemTemplate.ApiKey);
        Save(window, output, "13m-items-new-api-key");
        entries.CancelAddCommand.Press();

        entries.BeginAddOfKindCommand.Press(ItemTemplate.Card);
        Save(window, output, "13n-items-new-card");
        entries.CancelAddCommand.Press();

        entries.BeginAddOfKindCommand.Press(ItemTemplate.Database);
        Save(window, output, "13o-items-new-database");
        entries.CancelAddCommand.Press();

        entries.Selected = entries.Rows.First(row => row.Title == "github");
        WindowInput.Drain();
        entries.Detail!.History.ToggleCommand.Press();
        WindowInput.Drain();
        // The history in place of the fields, nothing chosen (208).
        Save(window, output, "14a-secrets-history-list");
        entries.Detail.History.Selected = entries.Detail.History.Rows[0];
        WindowInput.Drain();
        window.GetVisualDescendants().OfType<BoxedTable>().Single(card => card.Name == "RevisionCard").BringIntoView();
        Save(window, output, "14-secrets-history");
        entries.Detail.History.ToggleCommand.Press();

        window.Width = 1000;
        window.Height = 680;
        entries.Selected = entries.Rows.First(row => row.Name == _apiHome);
        Save(window, output, "15-secrets-1000");

        // The breakpoints: under 1280 the sidebar and list narrow, under 1100 the sidebar folds to the icon rail, under 860 an open item takes the list's place.
        window.Width = 1100 - 1;
        window.Height = 800;
        entries.Selected = entries.Rows.First(row => row.Title == "github");
        Save(window, output, "16-secrets-1100");

        window.Width = 820;
        Save(window, output, "16b-secrets-820");

        window.Width = _width;
        window.Height = _height;
        DrawnFrame.Capture(window);
        shell.ToggleSidebar();
        Save(window, output, "16d-secrets-sidebar-hidden");
        shell.ToggleSidebar();

        entries.Selected = entries.Rows.First(row => row.Title == "github");
        Save(window, output, "17-items-flat");

        shell.Search = "git";
        Save(window, output, "17b-items-filter");

        shell.Search = "aws";
        Save(window, output, "17c-items-filter-hides-the-selected");

        shell.Search = "no-such-item";
        Save(window, output, "17d-items-no-match");
        shell.Search = string.Empty;

        // Searches that each find an item, since only those are kept, so the empty dropdown lists them above the items agents used.
        foreach (var earlier in new[] { "aws", "tag:work", "linear" })
        {
            shell.SearchBar.Run(earlier);
        }

        shell.SearchBar.Clear();
        entries.Selected = entries.Rows.First(row => row.Title == "github");
        shell.FocusSearch();
        WindowInput.Drain();
        DrawnFrame.Capture(window);
        AccentElements.AssertOne(window, null, "a focused search in the title bar");
        Save(window, output, "17e-items-search-focused");
        DrawSearchBar(window, shell, output);

        // The list's arrangements: by folder, a section folded, and the open item's Details.
        entries.Selected = entries.Rows.First(row => row.Title == "github");
        entries.GroupByCommand.Execute(ListGrouping.Folder);
        Save(window, output, "17g-items-grouped-by-folder");
        var older = entries.ListedRows.OfType<ListSection>().Last();
        entries.ToggleSectionCommand.Execute(older);
        Save(window, output, "17j-items-section-folded");
        entries.ToggleSectionCommand.Execute(entries.ListedRows.OfType<ListSection>().Single(row => row.Key == older.Key));
        entries.GroupByCommand.Execute(ListGrouping.None);
        entries.Selected = entries.Rows.First(row => row.Title == "github");
        Save(window, output, "17k-items-details-open");
        entries.Selected = entries.Rows.First(row => row.Title == "github");
        FocusTheList(window);

        entries.Selected = entries.Rows.First(row => row.Title == "github");
        entries.Detail!.EditCommand.Press();
        Save(window, output, "17f-items-edit");
        entries.Detail.CancelCommand.Press();

        // A row pointed at fills and shows its hover buttons (app 3); one the keyboard reached shows them with their keys (414, 406b).
        var pointed = window.GetVisualDescendants().OfType<FieldRow>().First(row => row.Name == "PasswordRow" && row.IsEffectivelyVisible);
        WindowInput.Hover(window, pointed);
        Save(window, output, "10h-secrets-hover");
        WindowInput.Leave(window);
        pointed.Focus(NavigationMethod.Tab);
        WindowInput.Drain();
        Save(window, output, "10k-secrets-key-hints");
        FocusTheList(window);

        window.Width = _width;
        window.Height = _height;
        entries.Detail!.RotateCommand.Press();
        Save(window, output, "17-secrets-rotate");
        entries.Detail.CancelRotateCommand.Press();

        entries.DeleteCommand.Press();
        WindowInput.Drain();
        Assert.True(entries.OffersRestore, "the delete's notice offers no Restore");
        Save(window, output, "18-secrets-delete");
        entries.UndoCommand.Press();

        SetDrawnState(entries, nameof(EntriesViewModel.Error), "acme.kdbx could not be written: the disk is full.");
        Save(window, output, "18b-items-problem-note");
        SetDrawnState(entries, nameof(EntriesViewModel.Error), null);

        // One field edited in place (app 4): the edit line under its value, the rest of the item as it shows.
        entries.Detail.EditCommand.Press();
        WindowInput.Drain();
        Save(window, output, "20-secrets-edit");
        entries.Detail.CancelCommand.Press();

        // A secret edited in place shows its value with its caret while the window is in front (app 5).
        entries.Detail.EditCommand.Press();
        WindowInput.Drain();
        Save(window, output, "20s-secrets-edit-secret");
        entries.Detail.CancelCommand.Press();

        // The title edited in place in the header (app 6).
        entries.Detail.EditCommand.Press();
        entries.Detail.DraftTitle = "github-work";
        WindowInput.Drain();
        Save(window, output, "19-secrets-edit-title");
        entries.Detail.CancelCommand.Press();

        // A custom field renamed in place, its type chip showing; then Add field's empty row (1101b).
        entries.Detail.EditCommand.Press();
        entries.Detail.EditorOf("Region").Name = "Zone";
        WindowInput.Drain();
        Save(window, output, "20c-secrets-edit-fields");
        entries.Detail.CancelCommand.Press();
        entries.Detail.BeginAddFieldCommand.Press();
        WindowInput.Drain();
        Save(window, output, "20h-secrets-add-field-row");
        _ = entries.Detail.AddedFields[^1].Value.PasteAt(0);
        WindowInput.Drain();
        Assert.True(entries.Detail.AddedFields[^1].Paste.IsOffered);
        Save(window, output, "20i-secrets-add-field-pasted-lines");
        entries.Detail.CancelCommand.Press();

        // The tags edited in place: a project tag typed, whose reach Save names before it writes.
        entries.Detail.EditCommand.Press();
        entries.Detail.DraftTag = "env:billing:staging";
        entries.Detail.SaveCommand.Press();
        WindowInput.Drain();
        Save(window, output, "20d-secrets-edit-reaches");
        entries.Detail.CancelCommand.Press();

        // The Delete key on a field asks first; once deleted, the notice offers Undo and the field stays in history (423).
        entries.Detail.DeleteFieldCommand.Press(entries.Detail.Fields.Single(row => row.Name == "Region"));
        WindowInput.Drain();
        Save(window, output, "23a-secrets-delete-field-asks");
        entries.Detail.ConfirmRemoveFieldCommand.Press();
        WindowInput.Drain();
        Assert.True(entries.OffersUndoLink, "the field's deletion offers no Undo");
        Save(window, output, "23-secrets-field-deleted-undo");
        entries.UndoCommand.Press();
        WindowInput.Drain();

        // Generate on the saved password opens Edit with the popover at its Generate: a ready password, its settings, a passphrase and More.
        entries.Detail.GeneratePasswordCommand.Press();
        entries.Detail.CloseGeneratorCommand.Press();
        WindowInput.Drain();
        window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ReplacementPasswordGenerate" && button.IsEffectivelyVisible).Focus();
        entries.Detail.OpenGeneratorCommand.Press();
        LetThePopoverSettle();
        Save(window, output, "20b-secrets-edit-generated");
        var popover = entries.Detail.GeneratorPopover!;
        popover.OpenSettingsCommand.Press();
        Save(window, output, "20g-generator-settings");
        popover.OpenMoreCommand.Press();
        popover.Generator.UseWords = true;
        popover.Generator.Capitalize = true;
        Save(window, output, "20e-generator-passphrase");
        popover.Generator.UseWords = false;
        popover.Generator.AvoidsLookalikes = true;
        Save(window, output, "20f-generator-more");

        // Settings nothing meets: the reason, and no value to use.
        var (uppercase, lowercase, digits, symbols) = (popover.Generator.Uppercase, popover.Generator.Lowercase, popover.Generator.Digits, popover.Generator.Symbols);
        popover.Generator.Uppercase = popover.Generator.Lowercase = popover.Generator.Digits = popover.Generator.Symbols = false;
        Assert.NotNull(popover.Generator.Error);
        Save(window, output, "20g-generator-nothing-chosen");
        (popover.Generator.Uppercase, popover.Generator.Lowercase, popover.Generator.Digits, popover.Generator.Symbols) = (uppercase, lowercase, digits, symbols);
        popover.UseCommand.Press();
        LetThePopoverSettle();
        entries.Detail.SaveCommand.Press();
        Save(window, output, "20h-details-generated-passwords");

        shell.OpenGeneratorCommand.Press();
        LetThePopoverSettle();
        Save(window, output, "13b-secrets-generate");
        shell.GeneratorPopover!.Generator.UseWords = true;
        Save(window, output, "13c-secrets-generate-words");
        shell.CloseGeneratorCommand.Press();
        LetThePopoverSettle();

        shell.OpenGeneratorHistoryCommand.Press();
        Save(window, output, "13d-generator-history");
        shell.CloseGeneratorHistoryCommand.Press();

        shell.Search = "no-such-secret";
        Save(window, output, "23-secrets-no-match");
        shell.Search = string.Empty;

        window.Close();
    }

    /// <summary>The lock screen's states and the KDBX import dialog over the shell.</summary>
    private static void DrawLockAndImport(DemoVault demo, string output)
    {
        Core.Recent.RecentVaults.Save(
            KeypasteHome.RecentPath(demo.Home),
            [new Core.Recent.RecentVault(demo.Path, AppClock.Start)]);

        var picker = new FakeVaultFilePicker();

        using (var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start)))
        using (var unlock = new UnlockViewModel(session, demo.Home, picker, () => { }, lockedBy: VaultLockReason.Idle))
        {
            var window = Show(new UnlockView { DataContext = unlock });

            foreach (var c in "hunter22")
            {
                unlock.Type(c);
            }

            Save(window, output, "80-lock-idle");

            Wait(unlock.UnlockAsync());
            Assert.True(unlock.IsError);
            Save(window, output, "85-lock-wrong-password");

            picker.NewPath = Path.Combine(demo.Home, "work.kdbx");
            Assert.True(unlock.StartCreateCommand.CanExecute(null));
            Wait(unlock.StartCreateAsync());
            Save(window, output, "82-lock-create");
            SetDrawnState(unlock, nameof(unlock.Busy), true);
            Save(window, output, "82b-lock-creating");
            SetDrawnState(unlock, nameof(unlock.Busy), false);

            foreach (var c in "one")
            {
                unlock.TypeNew(c);
            }

            foreach (var c in "two")
            {
                unlock.TypeConfirm(c);
            }

            Wait(unlock.CreateAsync());
            Assert.True(unlock.IsError);
            Save(window, output, "86-lock-create-mismatch");
            window.Close();
        }

        var empty = Directory.CreateTempSubdirectory("keypaste-screens-empty-").FullName;

        try
        {
            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
            using var welcome = new UnlockViewModel(session, empty, picker, () => { });
            var window = Show(new UnlockView { DataContext = welcome });
            Save(window, output, "81-lock-welcome");
            window.Close();

            var personal = Path.Combine(empty, "personal.kdbx");
            File.WriteAllBytes(personal, [1]);
            var ini = Path.Combine(empty, "keepassxc.ini");
            File.WriteAllText(ini, $"[General]\nLastActiveDatabase={demo.Path.Replace('\\', '/')}\nLastDatabases={personal.Replace(@"\", @"\\", StringComparison.Ordinal)}\n");
            using var fromKeePassXc = new UnlockViewModel(session, empty, picker, () => { }, keePassXcConfigs: () => [ini]);
            window = Show(new UnlockView { DataContext = fromKeePassXc });
            Save(window, output, "81b-lock-welcome-keepassxc");
            window.Close();
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }

        var source = Path.Combine(demo.Home, "personal.kdbx");

        using (var foreign = ClaimedVault.Create(source, "keepassxc-demo"))
        {
            foreign.AddEntry(new VaultEntry { Title = "Checking", Username = "maya.ortiz", Password = "demo-bank-1", GroupPath = "Banking" });
            foreign.AddEntry(new VaultEntry { Title = "Savings", Username = "maya.ortiz", Password = "demo-bank-2", GroupPath = "Banking" });
            foreign.AddEntry(new VaultEntry { Title = "fastmail", Username = "maya@example.org", Password = "demo-mail", GroupPath = "Email" });
            foreign.AddEntry(new VaultEntry { Title = "homelab", Username = "maya", Password = "demo-ssh-1", GroupPath = "SSH" });
            foreign.AddEntry(new VaultEntry { Title = "nas", Username = "admin", Password = "demo-ssh-2", GroupPath = "SSH" });
            foreign.AddEntry(new VaultEntry { Title = "POSTGRES_URL", Password = "demo-pg", GroupPath = "env/acme-jobs" });
            foreign.AddEntry(new VaultEntry { Title = "QUEUE_TOKEN", Password = "demo-queue", GroupPath = "env/acme-jobs" });
            foreign.AddEntry(new VaultEntry { Title = "old router", Password = "demo-old", GroupPath = "Email" });
            foreign.RemoveEntry(new EntryName("Email", "old router"));
            foreign.Save();
        }

        using (var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start)))
        {
            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
            }

            picker.ExistingPath = source;
            using var shell = new ShellViewModel(session, demo.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: picker);
            var window = Show(new ShellView { DataContext = shell });

            Wait(shell.ImportCommand.PressAsync());
            Wait(shell.ImportSheet!.ChooseCommand.ExecuteAsync(null));
            shell.ImportSheet!.ContinueCommand.Execute(null);
            var import = shell.Import!;

            foreach (var c in "keepass")
            {
                import.TypePassword(c);
            }

            Save(window, output, "93-import-locked");
            SetDrawnState(import, nameof(import.Busy), true);
            Save(window, output, "93b-import-unlocking");
            SetDrawnState(import, nameof(import.Busy), false);

            Wait(import.UnlockAsync());
            Assert.True(import.HasMessage);
            Save(window, output, "98-import-wrong-password");

            foreach (var c in "keepassxc-demo")
            {
                import.TypePassword(c);
            }

            Wait(import.UnlockAsync());
            Assert.True(import.IsDecrypted, import.Message);
            Save(window, output, "94-import-mapped");

            import.Rows.First(row => row.SourceGroup == "SSH").Destination = ".keypaste/ssh";
            Save(window, output, "95-import-blocked");

            import.Rows.First(row => row.SourceGroup == "SSH").Destination = "personal/SSH";
            import.KeepEditingInPlace = true;
            Save(window, output, "96-import-in-place");

            import.KeepEditingInPlace = false;
            import.ConfirmCommand.Press();
            Assert.Null(shell.Import);
            Save(window, output, "97-import-done");

            var damaged = Path.Combine(demo.Home, "notes.kdbx");
            File.WriteAllText(damaged, "not a vault");
            shell.OpenImport(damaged);
            Assert.True(shell.Import!.IsUnreadable);
            Save(window, output, "99-import-unreadable");
            shell.Import!.CancelCommand.Press();

            var export = Path.Combine(demo.Home, "bitwarden_export.json");
            File.WriteAllText(export, """
                {
                  "encrypted": false,
                  "folders": [ { "id": "folder-personal", "name": "Personal" } ],
                  "items": [
                    {
                      "id": "item-github", "type": 1, "name": "github",
                      "login": { "username": "maya@acme.dev", "password": "demo-bw-gh", "totp": "JBSWY3DPEHPK3PXP", "uris": [ { "match": null, "uri": "https://github.com" } ] }
                    },
                    {
                      "id": "item-fastmail", "folderId": "folder-personal", "type": 1, "name": "fastmail",
                      "fields": [ { "name": "Password", "value": "demo-bw-old", "type": 1, "linkedId": null } ],
                      "login": { "username": "maya@example.org", "password": "demo-bw-mail" }
                    },
                    {
                      "id": "item-visa", "folderId": "folder-personal", "type": 3, "name": "Visa",
                      "card": { "cardholderName": "Maya Ortiz", "brand": "Visa", "number": "4111111111111111", "expMonth": "4", "expYear": "2030", "code": "123" }
                    },
                    { "id": "item-router", "type": 1, "name": "old router", "deletedDate": "2025-01-01T00:00:00.000Z", "login": { "password": "demo-bw-router" } }
                  ]
                }
                """);
            session.Unlocked!.AddEntry(new VaultEntry { GroupPath = ExportImportViewModel.Folder, Title = "github", Password = "demo-held" });
            shell.OpenImport(export);
            var exported = shell.ExportImport!;
            Wait(exported.ReadAsync());
            Assert.True(exported.HasHeld);
            Save(window, output, "9a-export-preview");

            exported.ConfirmCommand.Press();
            Assert.True(exported.IsImported, exported.Message);
            Save(window, output, "9b-export-imported");
            exported.CancelCommand.Press();
            window.Close();
        }

        using (var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start)))
        using (var handOff = new UnlockViewModel(session, demo.Home, picker, () => { }))
        {
            Assert.True(handOff.Offer(source, null));
            var window = Show(new UnlockView { DataContext = handOff });
            Save(window, output, "87-lock-hand-off");
            window.Close();
        }

        Core.Recent.RecentVaults.Save(
            KeypasteHome.RecentPath(demo.Home),
            [
                new Core.Recent.RecentVault(demo.Path, AppClock.Start),
                new Core.Recent.RecentVault(source, AppClock.Start.AddMinutes(-5)),
                new Core.Recent.RecentVault(Path.Combine(demo.Home, "moved.kdbx"), AppClock.Start.AddDays(-2)),
            ]);

        using (var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start)))
        using (var unlock = new UnlockViewModel(session, demo.Home, picker, () => { }, lockedBy: VaultLockReason.Requested))
        {
            var window = Show(new UnlockView { DataContext = unlock });
            Save(window, output, "83-lock-recent");

            Assert.True(unlock.OffersRestore);
            unlock.StartRestoreCommand.Press();
            Save(window, output, "84-lock-restore");

            var restore = unlock.Restore!;
            SetDrawnState(restore, nameof(restore.Busy), true);
            Save(window, output, "84b-lock-restore-checking");
            SetDrawnState(restore, nameof(restore.Busy), false);

            foreach (var c in "wrong")
            {
                restore.Type(c);
            }

            Wait(restore.CheckAsync());
            Assert.True(restore.IsError);
            Save(window, output, "88-lock-restore-refused");

            foreach (var c in _master)
            {
                restore.Type(c);
            }

            Wait(restore.CheckAsync());
            Assert.True(restore.IsConfirming, restore.Message);
            Save(window, output, "89-lock-restore-confirm");
            window.Close();
        }
    }

    internal static MainWindow Show(Control content)
    {
        var window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = content;
        window.Show();
        WindowInput.Drain();
        return window;
    }

    /// <summary>Runs the dispatcher until <paramref name="done"/> holds, for work started without a task to wait on.</summary>
    private static void Until(Func<bool> done) =>
        Eventually.Holds(() => { WindowInput.Drain(); return done(); }, TimeSpan.FromSeconds(30), "the work never finished");

    /// <summary>Runs the dispatcher until <paramref name="task"/> is done, for work that hops off the UI thread.</summary>
    private static void Wait(Task task)
    {
        Eventually.Holds(() => { WindowInput.Drain(); return task.IsCompleted; }, TimeSpan.FromSeconds(30), "the task never finished");
        task.GetAwaiter().GetResult();
    }

    /// <summary>The env release and run prompts beside the credential one, each at its own size.</summary>
    private static void DrawSameNameItems(string output)
    {
        using var shell = new RenderedShell(seed: vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "Mail", Username = "alice@example.test", Password = "alice-password", Url = "https://mail.example.test", GroupPath = "services" });
            vault.AddEntry(new VaultEntry { Title = "Mail", Username = "bob@example.test", Password = "bob-password", Url = "https://mail.example.test", GroupPath = "services" });
            vault.AddEntry(new VaultEntry { Title = "Forum", Username = "carol@example.test", Password = "carol-password", Url = "https://forum.example.test", GroupPath = "services" });
            vault.SetRecyclesDeletedEntries(false);
        });
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        items.Selected = items.Rows.Single(row => row.Username.StartsWith("alice", StringComparison.Ordinal));
        Save(shell.Window, output, "12a-items-same-name");

        var (width, height) = (shell.Window.Width, shell.Window.Height);
        shell.Window.Width = 720 * InterfaceZoom.Factor;
        Save(shell.Window, output, "12b-items-same-name-720");
        shell.Window.Width = width;
        shell.Window.Height = height;

        items.DeleteCommand.Press();
        Save(shell.Window, output, "12c-items-same-name-delete");
        items.CancelDeleteCommand.Press();

        // The access card, with a release recorded under the name both items have.
        var released = EntryActivity.Build(
            [],
            string.Empty,
            ApproverActivity.None,
            [new ReleaseSeen("services/Mail", "claude-code", "always allowed", AppClock.Start.AddMinutes(-4))],
            AppClock.Start,
            [new AgentReach("claude-code", (_, _) => ExposureReach.Entry)]);
        items.Detail!.Apply(released);

        foreach (var row in items.Rows)
        {
            row.Apply(released, AppClock.Start);
        }

        shell.Window.Height = 1400;
        Save(shell.Window, output, "12d-items-same-name-agent-access");
        shell.Window.Height = height;

        DrawSameNameNothingTells(output);
        DrawSameNameElsewhere(output);
    }

    private static void DrawSameNameNothingTells(string output)
    {
        using var shell = new RenderedShell(seed: vault =>
        {
            vault.AddEntry(new VaultEntry { Title = "Mail", Password = "first-password", GroupPath = "services" });
            vault.AddEntry(new VaultEntry { Title = "Mail", Password = "second-password", GroupPath = "services" });
            vault.SetRecyclesDeletedEntries(false);
        });
        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);

        items.Selected = items.Rows.First(row => row.Title == "Mail");
        Save(shell.Window, output, "12e-items-same-name-nothing-tells");

        var (width, height) = (shell.Window.Width, shell.Window.Height);
        shell.Window.Width = 720 * InterfaceZoom.Factor;
        Save(shell.Window, output, "12f-items-same-name-nothing-tells-720");
        shell.Window.Width = width;
        shell.Window.Height = height;

        items.DeleteCommand.Press();
        Save(shell.Window, output, "12g-items-same-name-nothing-tells-delete");
        items.CancelDeleteCommand.Press();
    }

    private static void DrawSameNameElsewhere(string output)
    {
        using var shell = new RenderedShell(seed: vault =>
        {
            const string Notes = "OPENAI_API_KEY=sk-abcdefghijklmnopqrstuvwxyz0123456789";
            vault.AddEntry(new VaultEntry { Title = "Mail", Username = "alice@example.test", Password = "alice-password", Notes = Notes, GroupPath = "services" });
            vault.AddEntry(new VaultEntry { Title = "Mail", Username = "bob@example.test", Password = "bob-password", Notes = Notes, GroupPath = "services" });
            vault.AddEntry(new VaultEntry { Title = "Forum", Username = "carol@example.test", Password = "carol-correct-horse-battery-staple", GroupPath = "services" });
            vault.AddEntry(new VaultEntry { Title = "Forum", Username = "alex@example.test", Password = "alex-correct-horse-battery-staple", GroupPath = "services" });
        });

        Wait(shell.Shell.Recommendations.Checking);
        shell.Show<RecommendationsViewModel>(DestinationKind.Recommendations);
        var (settingsWidth, settingsHeight) = (shell.Window.Width, shell.Window.Height);
        shell.Window.Height = 1400;
        Save(shell.Window, output, "12h-recommendations-same-name");

        var items = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        foreach (var row in items.Rows.Where(row => row.Title == "Forum").ToList())
        {
            items.Selected = row;
            items.DeleteCommand.Press();
        }

        var trash = shell.Show<TrashViewModel>(DestinationKind.Trash);
        Assert.Equal(2, trash.Rows.Count(row => row.Title == "Forum"));
        shell.Window.Width = settingsWidth;
        Save(shell.Window, output, "12i-trash-same-name");

        shell.Window.Height = settingsHeight;
        trash.SelectedRows.Clear();
        trash.Rows.ToList().ForEach(trash.SelectedRows.Add);
        trash.PurgeCommand.Press();
        Save(shell.Window, output, "12j-trash-same-name-confirm");
        trash.CancelConfirmCommand.Execute(null);

        // Four, so that two still look alike if the minute turns while they go.
        shell.Session.Write(vault =>
        {
            for (var twin = 0; twin < 4; twin++)
            {
                vault.AddEntry(new VaultEntry { Title = "Wiki", Username = "carol@example.test", Password = "carol-wiki-horse-battery-staple", GroupPath = "services" });
                vault.RemoveEntry(new EntryName("services", "Wiki"));
            }

            return true;
        }, _ => true);
        trash.Load();
        trash.Selected = trash.Rows.First(row => trash.Rows.Any(row.LooksLike));
        trash.PurgeCommand.Press();
        Assert.True(trash.LeavesLookAlike);
        Save(shell.Window, output, "12k-trash-look-alike-confirm");
    }

    private static void DrawTerms(string output)
    {
        var terms = new LegalTextWindow { DataContext = LegalText.Terms };
        terms.Show();
        Save(terms, output, "00e-terms-window");
        terms.Close();

        var asked = new TermsAgreementWindow { DataContext = new TermsAgreementViewModel(Core.Terms.TermsOfUse.Carried, Resources.Strings.AgreeingSendsYourSignInLink, () => { }) };
        asked.Show();
        Save(asked, output, "00i-sign-in-terms-asked");
        asked.Close();
    }

    /// <summary>claude-code, as the prompts' frames name it.</summary>
    private static readonly RequesterIdentity _requester = new("claude-code", null);

    /// <summary>The vault the prompts' frames name beside their item.</summary>
    private const string _promptVault = "Acme";

    private static void DrawPrompts(string output)
    {
        var directory = OperatingSystem.IsWindows() ? @"C:\Users\maya\acme\api" : "~/acme/api";
        string[] keys = ["DATABASE_URL", "STRIPE_SECRET_KEY", "STRIPE_RESTRICTED_KEY_FOR_WEBHOOK_SIGNING_IN_PRODUCTION"];
        var preview = new EnvPreview("acme-api", keys) { Sources = [.. keys.Select(key => new EnvSource(key, new EntryName("env/acme-api", ".env"), key))] };
        var env = EnvReleasePrompt.For(preview, ["npm", "run", "migrate"], directory) with { Identity = new RequesterIdentity(EnvReleasePrompt.RunnerName, "Terminal") };
        DrawWindow(new EnvApprovalWindow(new EnvApprovalViewModel(env)), output, "91b-env-approval");
        var shell = ShellLoadPrompt.For(preview with { Profile = "dev" }, directory, "zsh (pid 4242)", "Cursor");
        DrawWindow(new ShellApprovalWindow(new ShellApprovalViewModel(shell)), output, "91b2-shell-approval");
        var allow = FolderAllowPrompt.For("~/code/myapp", "myapp", "k7f3amnb", "dev", null, null) with { Identity = new RequesterIdentity(EnvReleasePrompt.RunnerName, "Terminal") };
        DrawWindow(new FolderAllowWindow(new FolderAllowViewModel(allow) { Vault = "Personal" }), output, "91b3-folder-allow");
        DrawWindow(new FolderAllowWindow(new FolderAllowViewModel(allow with { Folder = "~/Downloads/myapp-copy", AllowedElsewhere = "~/code/myapp" }) { Vault = "Personal" }), output, "91b4-folder-allow-copied");
        var seal = FileSealPrompt.For(
            "~/code/myapp",
            "myapp",
            "[myapp id=p4qz9kab]\nDATABASE_URL=postgres://user:secret@db/app\nSENTRY_DSN=kp://myapp/SENTRY_DSN?id=vr44ldab",
            "# keypaste-seal: 1 k7f3amnb 9c1eAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAb20d",
            "[myapp id=p4qz9kab]\nDATABASE_URL=kp://myapp/DATABASE_URL?id=vr91akab",
            new DateTimeOffset(2026, 12, 3, 10, 14, 0, TimeSpan.Zero),
            null) with
        {
            Identity = new RequesterIdentity(EnvReleasePrompt.RunnerName, "Terminal"),
        };
        DrawWindow(new FileSealWindow(new FileSealViewModel(seal)), output, "91b5-file-seal");
        var unsealed = FileSealPrompt.For("~/code/api", "api", "[api id=p2wn8lrq]\nREDIS_URL=kp://api/REDIS_URL?id=vr0tq3ab\nLOG_LEVEL=debug", null, null, null, null) with
        {
            Identity = new RequesterIdentity(ShellLoadPrompt.HookName, "Terminal"),
        };
        DrawWindow(new FileSealWindow(new FileSealViewModel(unsealed)), output, "91b5b-file-seal-unsealed");

        var run = new RunPrompt
        {
            Client = "claude-code",
            Label = "claude-code",
            Identity = _requester,
            Reason = "Apply the new billing tables to the dev database.",
            ReasonWasTruncated = false,
            ReasonWasAltered = false,
            Program = OperatingSystem.IsWindows() ? @"C:\Program Files\nodejs\npm.cmd" : "/usr/local/bin/npm",
            Command = "npm run migrate",
            Directory = directory,
            Project = "acme-api",
            Profile = "dev",
            Variables = [new("DATABASE_URL", "env/acme-api/.env", "DATABASE_URL"), new("STRIPE_SECRET_KEY", "env/acme-api/.env", "STRIPE_SECRET_KEY")],
        };
        DrawWindow(new RunApprovalWindow(new RunApprovalViewModel(run)), output, "91c-run-approval");

        var stripe = new EntryName("Acme/Stripe", "Stripe live key");
        var protectedPrompt = ApprovalPrompt.For("claude-code", stripe, "STRIPE_SECRET_KEY", "Check the live webhook signing secret.", "claude-code") with
        {
            Identity = _requester,
            Protected = true,
        };
        DrawWindow(new ApprovalWindow(new ApprovalViewModel(protectedPrompt) { Vault = _promptVault }), output, "91d-approval-protected");
        var ordinary = ApprovalPrompt.For("claude-code", new EntryName("api", "Stripe"), "password", "Run the webhook tests against the dev Stripe account.", null);
        DrawWindow(new ApprovalWindow(new ApprovalViewModel(ordinary)), output, "91e3-approval-unnamed");

        var asked = ApprovalPrompt.For(
            "claude-code",
            _apiHome,
            "STRIPE_SECRET_KEY",
            "I need the \u202eproduction key to check the webhook.",
            "work laptop");
        DrawWindow(new ApprovalWindow(new ApprovalViewModel(asked)), output, "91e-approval");

        var save = SavePrompt.For("claude-code", "claude-code", "Acme/OpenAI", "OPENAI_API_KEY", "I rotated the eval key. Please store the new one for the eval runs.") with { Identity = _requester };
        using (var saving = new SaveValueViewModel(save, Keypaste.Desktop.Clipboard.NoClipboard.Instance, new ManualClock(AppClock.Start)) { Vault = _promptVault })
        {
            DrawWindow(new SaveValueWindow(saving), output, "91f-save-value");
        }

        DrawValuePrompts(output);

        var change = ItemChangePrompt.For("claude-code", "claude-code", new EntryName("Acme", "Old staging key"), new ItemChange(ItemChangeKind.MoveToTrash, null), "The staging key was rotated last week.") with { Identity = _requester };
        DrawWindow(new ItemChangeWindow(new ItemChangeViewModel(change) { Vault = _promptVault }), output, "91g-item-change");

        var set = SetPrompt.For("claude-code", "claude-code", [(new EntryName("Acme", "staging db"), "host"), (new EntryName("Acme", "staging db"), "password"), (new EntryName("Acme/ssh", "deploy"), "password")], "Run the migration against the staging database.") with { Identity = _requester };
        DrawWindow(new SetApprovalWindow(new SetApprovalViewModel(set)), output, "91l-linked-set");

        DrawWindow(
            new TerminalEditWindow(new TerminalEditViewModel(new TerminalEditPrompt
            {
                Command = "keypaste set",
                Item = "work/github",
                Changes = ["Replaces the password of work/github with the password the terminal sent; the old one stays in its history."],
            })),
            output,
            "91h-terminal-edit");

        DrawPickers(output);
        DrawBrowserPrompts(output);

        var arming = new ApprovalWindow(new ApprovalViewModel(StripeTestKey()) { Vault = _promptVault });
        arming.Show();
        Save(arming, output, "91j-approval-arming");
        arming.Close();
    }

    /// <summary>The card family under the design's shot numbers: app 08, 301 to 306, 420 and the Windows and Linux cards (502, 504).</summary>
    internal static void DrawCards(string output)
    {
        var newsletter = ApprovalPrompt.For("claude-code", new EntryName("keypaste-services", ".env.newsletter"), "DATABASE_URL", "Needed to run the newsletter migration.", "claude-code") with
        {
            Identity = new RequesterIdentity("Claude Code", null),
            OffersAlways = true,
        };
        DrawWindow(new ApprovalWindow(new ApprovalViewModel(newsletter) { Vault = "Personal" }), output, "app-08");
        DrawWindow(new ApprovalWindow(new ApprovalViewModel(newsletter) { Vault = "Personal" }), output, "502");
        DrawWindow(new ApprovalWindow(new ApprovalViewModel(newsletter) { Vault = "Personal" }), output, "504");

        DrawWindow(new ClashPickerWindow(new ClashPickerViewModel(ClashPickerTests.AgentPrompt()) { Vault = "Personal" }), output, "301-clash");
        var pick = ApprovalPrompt.For("claude-code", new EntryName("Stripe", "Secret key"), "password", "Needed to create the test webhook for the newsletter.", "claude-code") with
        {
            Identity = new RequesterIdentity("Claude Code", null),
            OffersAlways = true,
            Candidates =
            [
                new ItemCandidate { Name = new EntryName("Stripe", "Secret key"), Item = new string('a', 32), Title = "Secret key", Group = "Stripe", Username = "acme", Url = "https://dashboard.stripe.com" },
                new ItemCandidate { Name = new EntryName("Stripe", "Test key"), Item = new string('b', 32), Title = "Test key", Group = "Stripe", Username = "acme-test", Url = "https://dashboard.stripe.com" },
            ],
        };
        var picker = new ItemPickViewModel(pick) { Vault = "Personal" };
        picker.InLine(1, 2);
        DrawWindow(new ItemPickWindow(picker), output, "301-pick");

        var save = SavePrompt.For("claude-code", "claude-code", "keypaste-services/.env.newsletter", "NEWSLETTER_FROM", "The sender address changed; please store the new one.") with { Identity = new RequesterIdentity("Claude Code", null) };
        using (var saving = new SaveValueViewModel(save, Keypaste.Desktop.Clipboard.NoClipboard.Instance, new ManualClock(AppClock.Start)) { Vault = "Personal" })
        {
            DrawWindow(new SaveValueWindow(saving), output, "302");
        }

        RunPrompt Run(string stage) => new()
        {
            Client = "claude-code",
            Label = "claude-code",
            Identity = new RequesterIdentity("Claude Code", null),
            Reason = "Apply migration 0042 to the local database.",
            ReasonWasTruncated = false,
            ReasonWasAltered = false,
            Program = "/usr/local/bin/npm",
            Command = "npm run migrate",
            Directory = "~/code/keypaste-services",
            Project = "keypaste-services",
            Profile = stage,
            Variables = [new("DATABASE_URL", "env/keypaste-services/.env", "DATABASE_URL")],
        };
        DrawWindow(new RunApprovalWindow(new RunApprovalViewModel(Run("dev"))), output, "303");

        DrawWindow(
            new TerminalEditWindow(new TerminalEditViewModel(new TerminalEditPrompt
            {
                Command = "keypaste set",
                Item = "NEWSLETTER_FROM",
                Changes = ["Replaces the value of NEWSLETTER_FROM with the value the terminal sent; the old one stays in its history."],
            })),
            output,
            "304-edit");
        string[] keys = ["DATABASE_URL", "STRIPE_SECRET_KEY"];
        var preview = new EnvPreview("keypaste-services", keys) { Sources = [.. keys.Select(key => new EnvSource(key, new EntryName("env/keypaste-services", ".env"), key))] };
        var shell = ShellLoadPrompt.For(preview with { Profile = "dev" }, "~/code/keypaste-services", "zsh (pid 4242)", "Terminal");
        DrawWindow(new ShellApprovalWindow(new ShellApprovalViewModel(shell)), output, "304-shell");

        var allow = FolderAllowPrompt.For("~/code/keypaste-services", "keypaste-services", "k7f3amnb", "dev", null, null) with { Identity = new RequesterIdentity(EnvReleasePrompt.RunnerName, "Terminal") };
        DrawWindow(new FolderAllowWindow(new FolderAllowViewModel(allow) { Vault = "Personal" }), output, "305");

        var first = new ApprovalViewModel(newsletter) { Vault = "Personal" };
        first.InLine(1, 3);
        DrawWindow(new ApprovalWindow(first), output, "306-1-of-3");
        var frame = new FrameTrustViewModel(new FrameTrustPrompt
        {
            Identity = Core.Browser.BrowserIdentity.ChromeWebStore,
            Pairing = "Chrome on work laptop",
            Top = "www.icloud.com",
            Frame = "idmsa.apple.com",
        });
        frame.InLine(2, 3);
        DrawWindow(new FrameTrustWindow(frame), output, "306-2-of-3");
        var expired = new RunApprovalViewModel(Run("prod"));
        expired.InLine(3, 3);
        expired.Withdraw();
        expired.Expire("Asked 09:40 \u00b7 no answer in 45 s");
        DrawWindow(new RunApprovalWindow(expired), output, "306-3-of-3-expired");

        var set = SetPrompt.For("claude-code", "claude-code", [(new EntryName("keypaste-services", "db"), "DATABASE_URL"), (new EntryName("keypaste-services", "db"), "DATABASE_PASSWORD"), (new EntryName("keypaste-services/ssh", "deploy"), "password")], "Run the migration against the staging database.") with { Identity = new RequesterIdentity("Claude Code", null) };
        DrawWindow(new SetApprovalWindow(new SetApprovalViewModel(set)), output, "420");
    }

    /// <summary>S-0001's picked screens: 4B an agent's ask for a missing value and its Save as a field… step, 5A the same prompt from a run, 7B the stage offer, its protected variant, 6A an agent's value and 10A the clash picker, unpicked and picked.</summary>
    private static void DrawValuePrompts(string output)
    {
        var clock = new ManualClock(AppClock.Start);

        void Draw(ValuePrompt prompt, string name, Action<ValuePromptViewModel>? before = null)
        {
            using var model = new ValuePromptViewModel(prompt, Keypaste.Desktop.Clipboard.NoClipboard.Instance, clock) { Vault = "Personal" };

            foreach (var key in "sk_test_51Hq8xT")
            {
                model.Value.Type(key);
            }

            before?.Invoke(model);
            DrawWindow(new ValuePromptWindow(model), output, name);
        }

        Draw(ValuePromptTests.AgentPrompt(), "91n-value-agent");
        Draw(ValuePromptTests.AgentPrompt(), "91o-value-save-step", model => model.SaveStepCommand.Execute(null));
        Draw(ValuePromptTests.RunPrompt(), "91p-value-run");
        DrawWindow(new StageReuseWindow(new StageReuseViewModel(ValuePromptTests.Offer()) { Vault = "Personal" }), output, "91q-stage-reuse");
        Draw(ValuePromptTests.AgentPrompt("prod") with { Reason = "Deploying the billing worker; it needs the live Stripe key." }, "91r-value-protected");
        Draw(ValuePromptTests.HookPrompt(), "91s-value-hook");
        Draw(ValuePromptTests.SuggestingPrompt(), "91t-value-suggestions");
        DrawWindow(new SuppliedValueWindow(new SuppliedValueViewModel(SuppliedValuePromptTests.Prompt()) { Vault = "Personal" }), output, "91u-supplied-value");
        DrawWindow(new ClashPickerWindow(new ClashPickerViewModel(ClashPickerTests.AgentPrompt()) { Vault = "Personal" }), output, "91v-clash-picker");
        var other = new ClashPickerViewModel(ClashPickerTests.AgentPrompt()) { Vault = "Personal" };
        other.Picked = other.Options[1];
        DrawWindow(new ClashPickerWindow(other), output, "91v2-clash-picker-other-picked");
    }

    /// <summary>The target's value request: claude-code asking for the Stripe test key's secret.</summary>
    private static ApprovalPrompt StripeTestKey() =>
        ApprovalPrompt.For("claude-code", new EntryName("Acme/Stripe", "Stripe test key"), "STRIPE_SECRET_KEY", "Run the webhook tests against the dev Stripe account.", "claude-code") with
        {
            Identity = _requester,
            OffersAlways = true,
        };

    /// <summary>The picker armed with nothing picked, with an item picked, with a protected one picked, and with as many items as it offers.</summary>
    private static void DrawPickers(string output)
    {
        static ItemCandidate Candidate(int number, string username, string url, bool protectedItem) => new()
        {
            Name = new EntryName("work", "GitHub"),
            Item = new string((char)('a' + number), 32),
            Title = "GitHub",
            Group = "work",
            Username = username,
            Url = url,
        };

        var pair = ApprovalPrompt.For("claude-code", new EntryName("work", "GitHub"), "password", "Push the release branch to the company repository.", "claude-code") with
        {
            Identity = _requester,
            OffersAlways = true,
            Candidates =
            [
                Candidate(0, "dana@acme.example", "https://github.com", protectedItem: false),
                Candidate(1, "dana-personal", "https://github.com/login", protectedItem: true),
            ],
        };
        var many = pair with
        {
            Candidates = [.. Enumerable.Range(0, ApprovalPrompt.MaximumCandidates).Select(number => Candidate(number, $"bot-{number + 1}", "https://github.com", protectedItem: false))],
        };

        foreach (var (prompt, pick, name) in new (ApprovalPrompt, int?, string)[]
        {
            (pair, null, "91k-picker-nothing-picked"),
            (pair, 0, "91k2-picker-picked"),
            (pair, 1, "91k3-picker-protected-picked"),
            (many, 3, "91k4-picker-most-items"),
        })
        {
            var picker = new ItemPickViewModel(prompt) { Vault = _promptVault };
            var window = new ItemPickWindow(picker);
            picker.Tick(TimeSpan.FromSeconds(28));
            picker.Arm();
            picker.Picked = pick is { } index ? picker.Rows[index] : null;
            window.Show();
            Save(window, output, name);
            window.Close();
        }
    }

    /// <summary>A browser asking to pair with its code, under a free name and a taken one.</summary>
    private static void DrawBrowserPrompts(string output)
    {
        var pairing = new PairingPrompt
        {
            Identity = Core.Browser.BrowserIdentity.ChromeWebStore,
            Code = "472 913",
            SuggestedName = "Chrome on work laptop",
            TakenNames = ["Firefox on work laptop"],
        };
        DrawWindow(new PairingWindow(new PairingViewModel(pairing)), output, "91m-pairing");
        DrawWindow(new PairingWindow(new PairingViewModel(pairing with { TakenNames = ["Chrome on work laptop"] })), output, "91m2-pairing-name-taken");
        DrawWindow(
            new FrameTrustWindow(new FrameTrustViewModel(new FrameTrustPrompt
            {
                Identity = Core.Browser.BrowserIdentity.ChromeWebStore,
                Pairing = "Chrome on work laptop",
                Top = "www.icloud.com",
                Frame = "idmsa.apple.com",
            })),
            output,
            "91m3-frame-trust");
    }

    private static void DrawWindow(PromptWindow window, string output, string name)
    {
        // A notice such as the migration summary waits on nothing, so it has no countdown to tick or button to arm.
        if (window.DataContext is PromptViewModel prompt)
        {
            prompt.Tick(TimeSpan.FromSeconds(28));
            prompt.Arm();
        }

        window.Show();
        Save(window, output, name);

        // Return presses only the focused button, so no button claims it with the Return key's sign.
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), block => block.Text is "\u21A9" or "\u21B5");
        window.Close();
    }

    /// <summary>A search shortcut whose default chord another app holds, so General draws its row with the note it is longest with.</summary>
    private static SearchShortcut TakenSearch(string home)
    {
#pragma warning disable CA2000 // The search shortcut owns the system's chord.
        var system = new FakeGlobalShortcut();
        system.Taken.Add(GlobalChord.Default(OperatingSystem.IsMacOS()));
        return new SearchShortcut(system, new DesktopPreferences(home), () => { });
#pragma warning restore CA2000
    }

    /// <summary>The trash with four deleted entries in it; drawn last, because it changes the demo vault.</summary>
    private static void DrawTrashWithRows(DemoVault demo, string output)
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
        }

        session.Unlocked!.RemoveEntry(new EntryName("Personal", "home wifi"));
        session.Unlocked.RemoveEntry(_openAi);
        session.Unlocked.RemoveEntry(new EntryName("Work", "github"));
        session.Unlocked.AddEntry(new VaultEntry { Title = "deploy-key" });
        session.Unlocked.RemoveEntry(new EntryName(string.Empty, "deploy-key"));
        session.Unlocked.Save();

        using var search = TakenSearch(demo.Home);
        using var shell = new ShellViewModel(session, demo.Home, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start)) { GlobalSearch = search };
        var window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();

        // Settings whole, tall enough that nothing is below the fold, once the unlock's recommendations are in.
        Eventually.Holds(() => { WindowInput.Drain(); return shell.Recommendations.Checking.IsCompleted; }, TimeSpan.FromSeconds(10), "the unlock's recommendations never came in");

        window.Height = 2200;
        shell.Current = Destinations.Of(DestinationKind.Settings);
        Save(window, output, "95-settings-whole");
        var settingsWidth = window.Width;
        window.Width = 720;
        Save(window, output, "95a-settings-720");
        shell.Current = Destinations.Of(DestinationKind.Recommendations);
        Save(window, output, "96a-recommendations-720");
        window.Width = settingsWidth;
        Save(window, output, "96-recommendations");
        window.Height = _height;

        shell.Current = Destinations.Of(DestinationKind.Diagnostics);
        Save(window, output, "95b-settings-diagnostics");

        shell.Current = Destinations.Of(DestinationKind.Trash);
        var trash = (TrashViewModel)shell.Content!;
        Save(window, output, "93a-trash-no-selection");
        trash.Selected = trash.Rows[0];
        Save(window, output, "93-trash-rows");

        trash.PurgeCommand.Press();
        Save(window, output, "94-trash-confirm");
        trash.CancelConfirmCommand.Execute(null);

        // Every row chosen, and the question about them all, which names three and counts the rest.
        trash.Rows.Where(row => !trash.SelectedRows.Contains(row)).ToList().ForEach(trash.SelectedRows.Add);
        Save(window, output, "93b-trash-several");
        trash.PurgeCommand.Press();
        Save(window, output, "94b-trash-confirm-several");
        trash.CancelConfirmCommand.Execute(null);
        window.Width = 720 * InterfaceZoom.Factor;
        Save(window, output, "93c-trash-several-720");
        trash.PurgeCommand.Press();
        Save(window, output, "94c-trash-confirm-several-720");

        window.Close();
    }

    private static void DrawUnlock(DemoVault demo, string output)
    {
        Core.Recent.RecentVaults.Save(
            KeypasteHome.RecentPath(demo.Home),
            [new Core.Recent.RecentVault(demo.Path, AppClock.Start)]);

        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));
        using var unlock = new UnlockViewModel(session, demo.Home, new FakeVaultFilePicker(), () => { });
        var window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = unlock };
        window.Show();
        Save(window, output, "00-unlock");
        DrawUnlockStates(window, output, unlock, demo);

        window.Close();
        DrawUnlockWithTouchId(demo, output);
        DrawFirstRun(session, demo, output);
    }

    /// <summary>The unlock form typing, refusing a wrong password, unlocking, with a key file, and holding a browser's request.</summary>
    private static void DrawUnlockStates(Window window, string output, UnlockViewModel unlock, DemoVault demo)
    {
        foreach (var c in "hunter2")
        {
            unlock.Type(c);
        }

        Save(window, output, "00-unlock-typing");

        Wait(unlock.UnlockAsync());
        Assert.True(unlock.IsPasswordRefused);
        Save(window, output, "115-lock-wrong");

        SetDrawnState(unlock, nameof(unlock.UpgradeAsk), Core.Upgrades.UpgradeNotice.Ask(Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "Users", "maya", "vaults", "acme.kdbx")));
        Save(window, output, "00-unlock-upgrade-ask");
        SetDrawnState(unlock, nameof(unlock.UpgradeAsk), null);

        unlock.Type('x');
        SetDrawnState(unlock, nameof(unlock.Busy), true);
        Save(window, output, "00-unlock-unlocking");
        SetDrawnState(unlock, nameof(unlock.Busy), false);
        unlock.ClearPassword();

        var keyfile = Path.Combine(demo.Home, "acme.keyx");
        File.WriteAllText(keyfile, "demo");
        Assert.True(unlock.Offer(demo.Path, keyfile));
        foreach (var c in "hunter2hunter")
        {
            unlock.Type(c);
        }

        Save(window, output, "112-lock-keys");
        unlock.ClearPassword();
        unlock.ClearKeyfileCommand.Press();

        var clock = new ManualClock(AppClock.Start);
        var waiting = new WaitingToUnlock(clock);
        var vault = VaultIdentity.Of(demo.Home, demo.Path);
        waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", vault, "a value", out _);
        clock.Advance(TimeSpan.FromSeconds(12));
        waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", vault, "run npm test", out _);
        unlock.ShowWaiting(waiting.Waiting, clock.GetUtcNow());
        waiting.TryAdd(UnlockWaitKind.Browser, "Chrome", vault, "fill github.com", out _);
        unlock.ShowWaiting(waiting.Waiting, clock.GetUtcNow());
        unlock.Sleep();
        Save(window, output, "113-lock-waiting");
        unlock.Wake();
        unlock.ShowWaiting([], clock.GetUtcNow());
    }

    /// <summary>A vault Touch ID can open again: the password field with Touch ID at its end.</summary>
    private static void DrawUnlockWithTouchId(DemoVault demo, string output)
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: demo.Home, quickUnlock: new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName));
        session.TurnedOnEarlier(demo.Path);

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
        }

        Assert.True(session.CanResume(session.VaultPath));
        session.Lock(VaultLockReason.Manual);
        using var unlock = new UnlockViewModel(session, demo.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        var window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = unlock };
        window.Show();
        Save(window, output, "111-lock--at-rest");

        foreach (var c in "hunter2hun")
        {
            unlock.Type(c);
        }

        Save(window, output, "111-lock");
        window.Close();
    }

    /// <summary>The vault screen's other states: the create form a computer with no KeePass file found opens on, typed; the files found; and opening one.</summary>
    private static void DrawFirstRunSteps(UnlockViewModel creating, UnlockViewModel opening, string home, string output)
    {
        var window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = creating };
        window.Show();

        creating.BeginCreate(Path.Combine(home, "Personal.kdbx"));
        foreach (var c in "correct-horse-bat!")
        {
            creating.TypeNew(c);
        }

        Save(window, output, "104-create-vault");
        window.Close();

        window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = opening };
        window.Show();
        Save(window, output, "105-open-keepass--keepassxc");
        opening.FirstRun!.SelectedKeePassXc = opening.KeePassXc[0];
        foreach (var c in "first-run-de")
        {
            opening.Type(c);
        }

        Save(window, output, "105-open-keepass");
        window.Close();
    }

    /// <summary>The first run: the welcome with nothing found and with KeePassXC's databases, and a locked vault alone, with recent vaults and with Windows Hello, after the terms screen at the default window, then the terms window its link opens.</summary>
    private static void DrawFirstRun(AppVaultSession session, DemoVault demo, string output)
    {
        using var empty = new TempHome();
        var database = Path.Combine(empty.Path, "personal.kdbx");
        using (var kept = ClaimedVault.Create(database, "first-run-demo"))
        {
            kept.Save();
        }

        var ini = Path.Combine(empty.Path, "keepassxc.ini");
        File.WriteAllText(ini, $"[General]\nLastActiveDatabase={database.Replace('\\', '/')}\n");

        using var nothing = new UnlockViewModel(session, empty.Path, new FakeVaultFilePicker(), () => { });
        using var fromKeePassXc = new UnlockViewModel(session, empty.Path, new FakeVaultFilePicker(), () => { }, keePassXcConfigs: () => [ini]);
        using var locked = new UnlockViewModel(session, demo.Home, new FakeVaultFilePicker(), () => { });

        using var withRecents = new TempVault();
        var others = Enumerable.Range(1, 5).Select(number => Path.Combine(withRecents.Home, $"vault-{number}.kdbx")).ToList();
        others.ForEach(other => File.Copy(withRecents.Path_, other));
        Core.Recent.RecentVaults.Save(
            KeypasteHome.RecentPath(withRecents.Home),
            [new Core.Recent.RecentVault(withRecents.Path_, AppClock.Start), .. others.Select(other => new Core.Recent.RecentVault(other, AppClock.Start.AddDays(-1)))]);
        using var recents = new UnlockViewModel(session, withRecents.Home, new FakeVaultFilePicker(), () => { });

        using var helloSession = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start), home: withRecents.Home, hardwareKeys: new SoftwareYubiKey(new byte[20]), quickUnlock: new FakeQuickUnlockKeys());
        helloSession.TurnedOnEarlier(withRecents.Path_);

        using (var master = TempVault.Secret(TempVault.Password))
        {
            Assert.Equal(UnlockOutcome.Opened, helloSession.TryUnlock(withRecents.Path_, master.Value));
        }

        Assert.True(helloSession.CanResume(helloSession.VaultPath));
        helloSession.Lock(VaultLockReason.Manual);
        using var hello = new UnlockViewModel(helloSession, withRecents.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);

        foreach (var (name, model) in new[]
        {
            ("101-welcome", nothing),
            ("00c-first-run-locked", locked),
            ("00f-first-run-recents", recents),
            ("00g-first-run-windows-hello", hello),
        })
        {
            var window = new MainWindow { Width = WindowChrome.DefaultWidth, Height = WindowChrome.DefaultHeight };
            window.FindControl<ContentControl>("Root")!.Content = new UnlockView { DataContext = model };
            window.Show();
            Save(window, output, name);

            // Tall enough for the whole of it, however far the zoom scrolls it.
            window.Width = 720;
            window.Height = 2600;
            Save(window, output, name + "-720-whole");
            window.Close();
        }

        DrawFirstRunSteps(nothing, fromKeePassXc, empty.Path, output);

        DrawTerms(output);

        // Diagnostics' crash reports switch beside a waiting report, and its Delete asking first.
        var preferences = new DesktopPreferences(empty.Path);
        using var crashes = new CrashReporting(empty.Path, preferences, endpoint: null);
        crashes.SetSending(true);
        crashes.Crash(new InvalidOperationException("demo"));
        var settingsWindow = new MainWindow { Width = _width, Height = _height };
        var diagnostics = new DiagnosticsViewModel(session, empty.Path, crashes);
        settingsWindow.FindControl<ContentControl>("Root")!.Content = new DiagnosticsView { DataContext = diagnostics };
        settingsWindow.Show();
        Save(settingsWindow, output, "95c-diagnostics-report");
        diagnostics.Reports[0].AskDeleteCommand.Press();
        Save(settingsWindow, output, "95c-diagnostics-report-delete");
        settingsWindow.Close();
    }

    private static void DrawShell(DemoVault demo, string output)
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
        }

        var clock = new ManualClock(AppClock.Start);
        using var shares = DemoShares(session.Unlocked!, clock);
        TestAccount.SignIn(demo.Home);
        using var shell = new ShellViewModel(session, demo.Home, null, clipboard: new FakeClipboard(), clock: clock, picker: new FakeVaultFilePicker()) { ShareTransport = shares };
        var window = new MainWindow { Width = _width, Height = _height };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();
        shell.Suggestions.List(EverySuggestion());

        foreach (var destination in Destinations.All)
        {
            shell.Current = destination;

            if (shell.Content is SharingViewModel sharing)
            {
                DrawSharing(window, output, shell, sharing, shares, ScreenName(destination), demo.Home);
                continue;
            }

            if (shell.Content is EntriesViewModel entries)
            {
                entries.Selected = entries.Rows.FirstOrDefault(row => row.Title == "github");
            }

            if (shell.Content is EnvSetsViewModel env)
            {
                env.OpenCommand.Press("acme-api");
            }

            Save(window, output, ScreenName(destination));
        }

        window.Width = 720;
        window.Height = 520;

        foreach (var destination in Destinations.All)
        {
            shell.Current = destination;

            if (shell.Content is EnvSetsViewModel env)
            {
                env.OpenCommand.Press("acme-api");
            }

            if (shell.Content is not SharingViewModel)
            {
                Save(window, output, $"{ScreenName(destination)}-rail");
            }
        }

        window.Width = _width;
        window.Height = _height;

        DrawVaultStates(window, shell, demo.Path, output);
        DrawActivityStates(shell, window, demo.Home, output);

        shell.Current = Destinations.Of(DestinationKind.Entries);
        shell.ShowToast("Copied the username", ToastTone.Success);
        Save(window, output, "90-toast");

        window.Close();
    }

    /// <summary>
    /// The Activity screen under each filter, with the chain's verdict open, at the window's narrowest, and after a
    /// careless edit; then a machine with no log yet, and a filter nothing matches.
    /// </summary>
    /// <remarks>The edit comes last, because it leaves the demo log broken.</remarks>
    private static void DrawActivityStates(ShellViewModel shell, Window window, string home, string output)
    {
        shell.Current = Destinations.Of(DestinationKind.Log);
        var log = (LogViewModel)shell.Content!;

        log.Show(LogFilter.Denied);
        Save(window, output, "03-security-activity-log-denied");

        log.Show(LogFilter.You);
        Save(window, output, "03-security-activity-log-you");

        log.Show(LogFilter.Browser);
        Save(window, output, "03-security-activity-log-browser");

        log.Show(LogFilter.All);
        log.VerifyCommand.Press();
        Save(window, output, "03-security-activity-log-verify");
        log.VerifyCommand.Press();

        window.Width = 960;
        Save(window, output, "03-security-activity-log-narrow");
        window.Width = _width;

        var path = KeypasteHome.AuditPath(home);
        var lines = File.ReadAllText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var denied = Array.FindIndex(lines, line => line.Contains("the person denied it", StringComparison.Ordinal));
        lines[denied] = lines[denied].Replace("the person denied it", "the person okayed it", StringComparison.Ordinal);
        File.WriteAllText(path, string.Join('\n', lines) + '\n');
        log.Refresh();
        Save(window, output, "03-security-activity-log-broken");

        log.VerifyCommand.Press();
        Save(window, output, "03-security-activity-log-broken-verify");

        var fresh = Directory.CreateTempSubdirectory("keypaste-screens-empty-").FullName;
        try
        {
            DrawLogAlone(new LogViewModel(fresh, new ManualClock(AppClock.Start)), output, "03-security-activity-log-empty");

            var clock = new ManualClock(new DateTimeOffset(2026, 7, 28, 8, 1, 53, TimeSpan.Zero));
            Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(fresh), clock, out var agentsOnly, out var error), error);
            using (agentsOnly)
            {
                Assert.True(agentsOnly.TryAppend(
                    new AuditRecord
                    {
                        Tool = "list_entry_names",
                        Client = new AuditClient(AuditActor.Agent, "claude-code", "1.0.43", null),
                        Decision = AuditDecision.Granted,
                        Method = AuditMethod.Exposure,
                        Reason = "listed 3 item names",
                    },
                    out var failure), failure);
            }

            var agents = new LogViewModel(fresh, new ManualClock(AppClock.Start));
            agents.Show(LogFilter.You);
            DrawLogAlone(agents, output, "03-security-activity-log-you-empty");

            // 8A: a request for a value whose name the person denied, refused unasked, with Let it ask again open under it.
            Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(fresh), clock, out var refusals, out error), error);
            using (refusals)
            {
                foreach (var method in new[] { AuditMethod.Prompt, AuditMethod.NameDenied })
                {
                    Assert.True(refusals.TryAppend(
                        RequestRecords.Value(AuditClient.Of(AuditActor.Agent, "Claude Code", "2.1.0", "claude-code"), "myapp/dev", "STRIPE_KEY", "seed", AuditDecision.Denied, method, "refused", null, null, ValueRequester.Agent, ["**"], "session-one", "0123456789abcdef"),
                        out var failure), failure);
                }
            }

            var refused = new LogViewModel(fresh, new ManualClock(AppClock.Start), letAskAgain: _ => true);
            refused.Chosen = refused.Rows.First(row => row.Source.Method == "name-denied");
            DrawLogAlone(refused, output, "03-security-activity-log-refused-unasked");
        }
        finally
        {
            Directory.Delete(fresh, recursive: true);
        }
    }

    /// <summary>The Activity view on its own, the width of the shell's content area, for a state the demo home cannot reach.</summary>
    private static void DrawLogAlone(LogViewModel model, string output, string name)
    {
        var window = new Window { Width = (_width - 232) * InterfaceZoom.Factor, Height = 520 * InterfaceZoom.Factor, Content = new ZoomFrame(new LogView { DataContext = model }) };
        window.Show();
        Save(window, output, name);
        window.Close();
    }

    /// <summary>A project in its own shell, with a file picker so Import and Export draw enabled, in each state the screen reaches.</summary>
    private static void DrawEnv(DemoVault demo, string output)
    {
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

        using (var master = TempVault.Secret(_master))
        {
            Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(demo.Path, master.Value));
        }

        var clipboard = new FakeClipboard();
        using var shell = new ShellViewModel(session, demo.Home, null, clipboard: clipboard, clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());
        var window = new MainWindow { Width = _width, Height = 1000 };
        window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
        window.Show();

        shell.Current = Destinations.Of(DestinationKind.EnvSets);
        var screen = Assert.IsType<EnvSetsViewModel>(shell.Content);
        var project = screen.OpenProject!;
        Save(window, output, "40b-env-dev");
        project.SelectedProfile = "staging";
        Save(window, output, "40-env-staging");

        Revealing(window, "REDIS_URL", () => Save(window, output, "42-env-revealed"));

        // A click on a value copies it: Copied where it was clicked, as Passwords does, and the clipboard's countdown toast; the row stays as it was.
        PressValue(window, "CopyVariable:DATABASE_URL");
        Save(window, output, "42b-env-copied");
        shell.Clipboard.ClearNowCommand.Execute(null);
        WindowInput.Drain();

        window.Width = 960;
        Save(window, output, "44-env-narrow");
        Revealing(window, "DATABASE_URL", () => Save(window, output, "45-env-narrow-revealed"));
        window.Width = _width;

        // The add row while a variable is typed: the name in capitals as typed, a dot for each character of the value.
        project.Paste.NewName = "stripe webhook-secret";
        foreach (var c in "whsec_demo_render")
        {
            project.Paste.NewValue.Type(c);
        }

        Save(window, output, "41-env-add-row");
        project.Paste.Forget();

        // A whole .env pasted: new, replaced, unchanged and refused lines, by name only.
        clipboard.Plant("STRIPE_WEBHOOK_SECRET=whsec_demo\nSENTRY_DSN=https://demo@sentry.example/1\nDATABASE_URL=postgres://replaced\nREDIS_URL=redis://localhost:6379\nkpxc_note=refused\n");
        project.Paste.PasteCommand.Execute(null);
        WindowInput.Drain();
        Save(window, output, "41b-env-paste-preview");
        window.Width = 720 * InterfaceZoom.Factor;
        Save(window, output, "41c-env-paste-preview-720");
        window.Width = _width;
        project.Paste.CancelCommand.Press();

        SaveMenu(window, "ProjectMore", output, "41k-env-more-menu");
        SaveMenu(window, "NewButton", output, "41l-env-new-menu");

        // Where the sidebar is a rail, the project's name opens the menu of projects: beside the item pane, then over it.
        window.Width = 1000 * InterfaceZoom.Factor;
        SaveMenu(window, "ProjectMenu", output, "41m-env-projects-menu-1000");
        window.Width = 720 * InterfaceZoom.Factor;
        SaveMenu(window, "ProjectMenu", output, "41m-env-projects-menu-720");
        window.Width = _width;

        // Opening another project switches the screen to it, and back.
        screen.OpenCommand.Execute("acme-web");
        Save(window, output, "40c-env-list-switched");
        screen.OpenCommand.Execute("acme-api");
        project = screen.OpenProject!;
        project.SelectedProfile = "staging";

        // Rename… and Delete…, each saying what it changes before anything is written.
        project.BeginRenameCommand.Execute(null);
        project.RenameTo = "billing-api";
        Save(window, output, "49-env-rename");
        project.CancelRenameCommand.Execute(null);
        project.BeginDeleteCommand.Execute(null);
        Save(window, output, "49b-env-delete");
        project.CancelRemovalCommand.Execute(null);

        // A .env from anywhere, with its two choices.
        var downloads = Directory.CreateDirectory(Path.Combine(demo.Home, "downloads")).FullName;
        var chosen = Path.Combine(downloads, "staging.env");
        File.WriteAllText(chosen, "SENTRY_DSN=https://demo@sentry.example/1\nFEATURE_FLAGS=beta\n");
        project.Folder.ReviewFile(chosen);
        Save(window, output, "49c-env-import-choices");
        SaveDropDown(window, "ReviewStage", output, "49d-env-import-stage-menu");
        project.Folder.ReviewStage = Resources.Strings.NewStageLabel;
        project.Folder.NewReviewStage = "Preview EU";
        Save(window, output, "49e-env-import-new-stage");
        project.Folder.CancelMoveCommand.Execute(null);

        // A stage renamed in its row: prod to release stops it being protected, which its sheet asks about first.
        project.Columns.Single(column => column.Name == "prod").Rename!.Execute(null);
        project.StageRenameTo = "release";
        Save(window, output, "49f-env-stage-rename");
        project.ConfirmRenameStageCommand.Execute(null);
        Save(window, output, "49h-env-stage-rename-unprotected");
        project.CancelLooseningCommand.Execute(null);
        project.StageRenameTo = "staging";
        Save(window, output, "49g-env-stage-rename-taken");
        project.CancelRenameStageCommand.Execute(null);

        project.SelectedProfile = "prod";
        project.Copy.CopyDotEnvCommand.Execute(null);
        WindowInput.Drain();
        Save(window, output, "41e-env-copy-protected");
        project.Copy.CancelCopyCommand.Press();
        project.SelectedProfile = "staging";

        // The folder this computer allowed, holding a plain .env with names the stage lacks: the notice, then the move's review.
        var folder = Directory.CreateDirectory(Path.Combine(demo.Home, "acme-api")).FullName;
        File.WriteAllText(Path.Combine(folder, ".env"), "SENTRY_DSN=https://demo@sentry.example/1\nFEATURE_FLAGS=beta\nDATABASE_URL=postgres://local\n");
        session.Write(vault => Core.Projects.ProjectSealKey.Ensure(vault, "acme-api").Changed, changed => changed);
        session.Read(vault => session.FoldersOf(vault)!.TryAllow(folder, Core.Projects.ProjectRecords.Find(vault, "acme-api")!.Id, string.Empty, DateTimeOffset.UnixEpoch, out _), false);
        project.Folder.Refresh(project.Folder.Stages);
        Save(window, output, "41f-env-folder-banner");
        project.Folder.BeginMoveCommand.Press();
        Save(window, output, "41g-env-move-review");
        project.Folder.CancelMoveCommand.Press();

        project.Environments[0].AddEntry.Press();
        Save(window, output, "46-env-add-entry");
        project.CancelAddEntryCommand.Press();

        project.BeginReplace(project.Variables.First(row => row.Key == "DATABASE_URL"));
        Save(window, output, "46b-env-replace");
        project.CancelReplaceCommand.Press();

        // The item chosen joins the stage at once; then one taken out. Each says so with Undo.
        project.Environments[0].AddEntry.Press();
        Wait(project.AddItemCommand.ExecuteAsync(project.EntryCandidates[0]));
        SaveOffer("46c-env-entry-added");
        project.SelectedProfile = "staging";
        Wait(project.Rows.First(row => row.CanTakeOut).TakeOut!.ExecuteAsync(null));
        SaveOffer("47-env-remove-entry");

        void SaveOffer(string name)
        {
            WindowInput.Drain();
            var offer = Assert.Single(shell.Toasts.Shown, toast => toast.HasOffer);
            Save(window, output, name);
            offer.ActCommand.Press();
            WindowInput.Drain();

            foreach (var toast in shell.Toasts.Shown.ToList())
            {
                toast.CloseCommand.Press();
            }

            WindowInput.Drain();
        }

        // A stage with no variable yet, and a new project with none at all: the paste row is the next step.
        project.SelectedProfile = "qa";
        Save(window, output, "41h-env-empty-stage");
        screen.BeginAddCommand.Press();
        screen.NewProject = "fresh-api";
        screen.ConfirmAddCommand.Press();
        Save(window, output, "41i-env-empty-project");
        screen.OpenCommand.Press("acme-api");

        // A tag KeePassXC or a phone app wrote with a capital, left unsaved.
        project = screen.OpenProject!;
        session.Unlocked!.AddTag(project.Environments[0].Members[0].Entry, "env:acme-api:Prod");
        screen.Reload();
        Save(window, output, "48-env-ignored-tag");

        window.Close();

        static void Revealing(Window window, string key, Action draw)
        {
            var cell = window.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.DataContext is EnvVariableRow row && row.Key == key);
            cell.BeginReveal();
            draw();
            cell.EndReveal();
        }
    }

    /// <summary>Environments in a vault that holds none yet: the empty state, with New environment and Import .env.</summary>
    private static void DrawNoEnvironments(string output)
    {
        var folder = Directory.CreateTempSubdirectory("keypaste-render-none-").FullName;

        try
        {
            var path = Path.Combine(folder, "fresh.kdbx");
            using (var created = ClaimedVault.Create(path, _master))
            {
                created.Save();
            }

            using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(path, master.Value));
            }

            using var shell = new ShellViewModel(session, folder, null, clipboard: new FakeClipboard(), clock: new ManualClock(AppClock.Start), picker: new FakeVaultFilePicker());
            var window = new MainWindow { Width = _width, Height = _height };
            window.FindControl<ContentControl>("Root")!.Content = new ShellView { DataContext = shell };
            window.Show();
            shell.Current = Destinations.Of(DestinationKind.EnvSets);
            Save(window, output, "41j-env-none");
            window.Close();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A value shown in its cell, with the toggle saying Hide, then hidden again.</summary>
    private static void DrawRevealed(Window window, string output, string cellName, string frame)
    {
        var cell = window.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.Name == cellName && value.IsEffectivelyVisible);
        cell.BeginReveal();
        Save(window, output, frame);
        cell.EndReveal();
    }

    /// <summary>
    /// Four links as the vault would remember them, one per status, and a share server that knows
    /// the two still open: one untouched, one opened once, whose receipt names who opened it.
    /// The expired one's words are short enough to stay on one line each.
    /// </summary>
    private static FakeShareServer DemoShares(Vault vault, ManualClock clock)
    {
        var now = clock.GetUtcNow();
        var server = new FakeShareServer { Now = now };
        var store = new Core.Online.ShareStore(vault);

        void Add(string what, string field, string? to, TimeSpan ttl, TimeSpan age, int views, bool passphrase, int? viewsLeft)
        {
            var id = System.Buffers.Text.Base64Url.EncodeToString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
            var created = now - age;
            store.Add(new Core.Online.ShareInfo(id, what, field, to, created, created + ttl, views, passphrase, "https://api.keypaste.com"), "demo-revoke-" + id);

            if (viewsLeft is { } left)
            {
                server.Shares[id] = new FakeShareServer.Share("{}", left, created + ttl, FakeShareServer.Sha256("demo-revoke-" + id));
                if (left < views)
                {
                    server.Opens[id] = [(created + TimeSpan.FromHours(3), "jordan@acme.dev")];
                }
            }
        }

        Add("env/acme-api/.env", "STRIPE_SECRET_KEY", "maya@acme.dev", TimeSpan.FromHours(24), TimeSpan.FromHours(2), 1, true, viewsLeft: null);
        Add("Work/aws-console", "login", null, TimeSpan.FromDays(7), TimeSpan.FromDays(1), 3, true, viewsLeft: 2);
        Add("Personal/home wifi", "password", "sam", TimeSpan.FromHours(24), TimeSpan.FromMinutes(20), 1, false, viewsLeft: 1);
        Add("Work/github", "password", null, TimeSpan.FromHours(1), TimeSpan.FromHours(3), 1, true, viewsLeft: null);
        vault.Save();

        return server;
    }

    /// <summary>Security › Shared links unchecked, checking, checked and with a revoke asked for, then Share… from an item, filled in, creating and refused by the server.</summary>
    private static void DrawSharing(Window window, string output, ShellViewModel shell, SharingViewModel sharing, FakeShareServer shares, string name, string home)
    {
        Eventually.Holds(() => { WindowInput.Drain(); return !sharing.IsEmpty; }, TimeSpan.FromSeconds(5), "the share links never came in");

        Save(window, output, name + "-unchecked");

        var checking = new TaskCompletionSource();
        shares.Held = checking.Task;
        var refreshed = sharing.RefreshCommand.PressAsync();
        Save(window, output, name + "-checking");
        checking.SetResult();
        Wait(refreshed);
        shares.Held = null;
        Save(window, output, name);

        sharing.RevokeRowCommand.Press(sharing.Rows.First(row => row.Opens));
        Save(window, output, name + "-revoke");
        var wideForRevoke = window.Width;
        window.Width = 720;
        Save(window, output, name + "-revoke-720");
        window.Width = wideForRevoke;
        sharing.CancelRevokeCommand.Press();

        shell.Current = Destinations.Of(DestinationKind.Entries);
        shell.ShareCommand.Press(new EntryName("Work", "aws-console"));
        var dialog = shell.Share!;
        Save(window, output, "12-items-share");

        // A passphrase of the person's own, which its field asks for.
        dialog.PassphraseChoice = SharePassphraseChoice.Typed;
        Save(window, output, "12-items-share-passphrase");
        dialog.PassphraseChoice = SharePassphraseChoice.None;

        shares.Answer = _ => FakeShareServer.Json(System.Net.HttpStatusCode.NotFound, "{\"error\":\"not found\"}");
        var creating = new TaskCompletionSource();
        shares.Held = creating.Task;
        var created = dialog.CreateCommand.PressAsync();
        Save(window, output, "12-items-share-creating");
        creating.SetResult();
        Wait(created);
        shares.Held = null;
        Save(window, output, "12-items-share-unavailable");
        shares.Answer = null;
        dialog.PassphraseChoice = SharePassphraseChoice.Generated;
        Wait(dialog.RetryCommand.PressAsync());
        Save(window, output, "12-items-share-made");
        dialog.CancelCommand.Press();
        Wait(shell.Clipboard.ClearNowAsync());

        // A link someone sent, of the demo's AWS login: its sender and what opening tells them before a view is spent, the sheet once open, and its close question.
        var received = new SharePayload(
            "aws-console",
            [new ShareField("username", "maya.ortiz", FieldType.Text), new ShareField("password", "demo-aws-51Nf", FieldType.Secret), new ShareField("url", "https://console.aws.amazon.com", FieldType.Url)],
            shares.Now);
        var sealedShare = ShareCrypto.Seal(received, ReadOnlySpan<char>.Empty);
        var id = System.Buffers.Text.Base64Url.EncodeToString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        const string maya = "3a7c0b52-6a43-4d1e-9b1f-0d5a2c9e7f10";
        shares.Accounts[maya] = new FakeShareServer.Account("maya@acme.dev", shares.Now);
        shares.Shares[id] = new FakeShareServer.Share(sealedShare.Envelope, 1, shares.Now.AddDays(1), new string('0', 64), maya);
        Assert.True(ShareAddress.TryRead(ShareLink.Format(ShareEndpoint.Default, id, sealedShare.Key), out var address));
        shell.OpenReceived(address);
        Wait(shell.ReceivedOpening);
        Save(window, output, "12-items-share-receive-warning");
        Wait(shell.Received!.OpenCommand.PressAsync());
        Save(window, output, "12-items-share-receive");
        shell.Received.CloseCommand.Press();
        Save(window, output, "12-items-share-receive-close");
        shell.Received.ConfirmLeaveCommand.Press();

        // Signed out, the sheet asks for a keypaste account first, then waits on the emailed link.
        new AccountStore(home).Forget();
        shell.ShareCommand.Press(new EntryName("Work", "aws-console"));
        var signingIn = shell.Share!;
        Save(window, output, "12-items-share-signed-out");
        signingIn.SignIn!.Email = "sam@acme.dev";
        Wait(signingIn.SignIn.SendCommand.PressAsync());
        Save(window, output, "12-items-share-signing-in");
        signingIn.CancelCommand.Press();
        TestAccount.SignIn(home);
    }

    // Every line at its longest, so its place stands in the sidebar of every screen drawn here.
    private static Suggestion[] EverySuggestion() =>
    [
        new(SetUpKind.QuickUnlock, "fingerprint", Strings.UnlockWithWindowsHello, Strings.OpenThisVaultWithWindowsHelloAfterItLocks, Strings.TurnOn, () => Task.CompletedTask),
        new(SetUpKind.Browser, "globe", Strings.FillLoginsInYourBrowser, Strings.InstallOrConnectTheKeypasteExtension, Strings.Connect, () => Task.CompletedTask),
        new(SetUpKind.AITool, "shield", UseText.LetAsk("Claude Desktop"), Strings.ItAsksYouEachTimeUnlessYouAllowMore, Strings.Connect, () => Task.CompletedTask),
        new(SetUpKind.Import, "download", Strings.BringInYourPasswords, Strings.FromOtherAppsOrAFile, Strings.Import, () => Task.CompletedTask),
        new(SetUpKind.NoteKeys, "file-text", UseText.KeysLeftIn(1234), Strings.MoveThemIntoHiddenFields, Strings.Review, () => Task.CompletedTask),
    ];

    /// <summary>A place is named by its digit; a screen under one by its place's digit and both names.</summary>
    private static string ScreenName(Destination destination) =>
        destination.IsPlace
            ? $"{destination.Shortcut:00}-{Slug(destination.Title)}"
            : $"{Destinations.PlaceOf(destination).Shortcut:00}-{Slug(Destinations.PlaceOf(destination).Title)}-{Slug(destination.Title)}";

    private static void DrawApproval(string output, string name = "91-approval")
    {
        var model = new ApprovalViewModel(StripeTestKey()) { Vault = _promptVault };
        model.Tick(TimeSpan.FromSeconds(28));
        model.Arm();
        var window = new ApprovalWindow(model);
        window.Show();
        Save(window, output, name);
        window.Close();
    }

    /// <summary>Appends a granted credential line written <paramref name="ago"/> before now, as a bridge wrote it then.</summary>
    private static void Granted(string home, ManualClock clock, EntryName entry, string client, string vaultKey, TimeSpan ago)
    {
        var then = new ManualClock(clock.GetUtcNow() - ago);
        Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(home), then, out var log, out var error), error);

        using (log)
        {
            Assert.True(log.TryAppend(
                new AuditRecord
                {
                    Tool = "request_credential",
                    Client = new AuditClient(AuditActor.Agent, client, null, null),
                    Args = AuditArgs.ForCredentialRequest(EntryActivity.KeyOf(entry), "password", "demo"),
                    Decision = AuditDecision.Granted,
                    Method = AuditMethod.Prompt,
                    Reason = "a person approved this request",
                    Exposure = ["**"],
                    Vault = vaultKey,
                },
                out var failure), failure);
        }
    }

    /// <summary>The shared classes from Theme/*.axaml side by side, for checking them against the design.</summary>
    private static void DrawComponents(string output)
    {
        static Button Button(string text, string classes, bool enabled = true)
        {
            var button = new Button { Content = text, IsEnabled = enabled };
            button.Classes.AddRange(classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return button;
        }

        static TextBlock Text(string text, string classes)
        {
            var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            block.Classes.AddRange(classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return block;
        }

        static Border Box(string classes, Control? child = null)
        {
            var border = new Border { Child = child };
            border.Classes.AddRange(classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return border;
        }

        static StackPanel Row(params Control[] children)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.AddRange(children);
            return row;
        }

        var segments = Box("segmented", Row(
            new RadioButton { Content = "All", IsChecked = true, Classes = { "segment" } },
            new RadioButton { Content = "Agents", Classes = { "segment" } },
            new RadioButton { Content = "You", Classes = { "segment" } },
            new RadioButton { Content = "Denied", Classes = { "segment" } }));
        ((StackPanel)segments.Child!).Spacing = 0;

        var focused = new TextBox { Text = "DATABASE_URL", Width = 260, Classes = { "field", "mono" } };

        var icons = new WrapPanel { MaxWidth = 1180 };
        foreach (var key in Application.Current!.Resources.MergedDictionaries
            .Select(provider => provider is ResourceInclude include ? include.Loaded : provider)
            .OfType<IResourceDictionary>()
            .SelectMany(dictionary => dictionary.Keys.OfType<string>())
            .Where(key => key.StartsWith("Icon.", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal))
        {
            icons.Children.Add(new Border
            {
                Width = 36,
                Height = 32,
                Child = new KpIcon { Icon = key["Icon.".Length..], Size = 16 },
                [ToolTip.TipProperty] = key,
            });
        }

        var page = new StackPanel { Margin = new Thickness(32, 28), Spacing = 18 };
        page.Children.AddRange(
        [
            new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 24,
                Children = { new BrandLockup(), new BrandMark(), new BrandWordmark() },
            },
            Row(Text("Agents", "h1"), Text("New share link", "dialog-title"), Text("All items", "list-title"), Text("Always allowed", "dialog-title")),
            Row(Text("AI tools and tokens that can ask for secrets.", "subtitle"), Text("Value", "label"), Text("kp://acme-api/dev/DATABASE_URL", "mono")),
            Row(Button("Connect", ""), Button("Allow once", "primary"), Button("Deny", "ghost"), Button("End", "danger"), Button("New token", "link"), Button("Disabled", "primary", enabled: false), Button("Small", "sm"), Button("Large", "lg primary"), new Button { Classes = { "icon" }, Content = new KpIcon { Icon = "ellipsis", Size = 14 } }),
            Row(new TextBox { PlaceholderText = "Filter 7 secrets", Width = 260, Classes = { "field" } }, focused, new Keypaste.Desktop.Controls.SearchField { PlaceholderText = "Search secrets", Width = 300 }),
            Row(new ComboBox { Classes = { "field" }, ItemsSource = new[] { "As the vault's settings say", "Ask every time", "No values, only commands" }, SelectedIndex = 1, Width = 240 }, new CheckBox { Content = "Require a passphrase", IsChecked = true }, new CheckBox { Content = "Unchecked" }, new ToggleSwitch { IsChecked = true, Content = "Keep editing in place" }, new ToggleSwitch { IsChecked = false }),
            Row(segments, new TagChip { Content = "dev" }, new TagChip { Classes = { "outline" }, Content = "inject-only" }, new TagChip { Content = "approval required" }, new KeyHint { Content = Text("Ctrl K", "") }),
            Row(Box("dot ok"), Text("Allowed", "ok medium"), Box("dot danger"), Text("Denied", "danger medium"), Box("dot info"), Text("Token", "info medium"), Box("dot attention"), Text("0:28", "mono size-12"), new ProgressBar { Classes = { "thin" }, Value = 70, Width = 150 }),
            Row(
                new Border { Classes = { "card" }, Width = 260, Child = Text("card: hairline, no fill", "") },
                new Border { Classes = { "card", "filled" }, Width = 260, Child = Text("card filled", "") },
                new Border { Classes = { "terminal" }, Width = 300, Padding = new Thickness(12, 10), Child = Text("› keypaste run --stage dev -- npm start", "") }),
            Row(
                new SheetBox { Width = 360, Content = new StackPanel { Spacing = 8, Children = { Text("claude-code wants 2 secrets", "dialog-title"), Text("via MCP · ~/acme/api · stage dev", "subtitle") } } },
                new ToastBox { Classes = { "success" }, Message = "Allowed claude-code for 1 hour" }),
            icons,
        ]);

        var window = new Window { Width = _width * InterfaceZoom.Factor, Height = 900 * InterfaceZoom.Factor, Content = new ZoomFrame(new ScrollViewer { Content = page }) };
        window.Show();
        focused.Focus();
        Save(window, output, "92-components", sheet: true);
        window.Close();
    }

    /// <summary>
    /// Each shared control in every state it draws, a row a class: rest, pointed, pressed, focused from the keyboard, disabled and busy, so hover and press
    /// contrast are read from a frame rather than from tokens. A state is set as its pseudo-class; the one control the keyboard holds draws the window's ring.
    /// </summary>
    private static void DrawComponentStates(string output)
    {
        string[] states = ["", ":pointerover", ":pressed", ":focus-visible", ":disabled", "busy"];

        static Control InState(Control control, string state)
        {
            if (state == ":disabled")
            {
                control.IsEnabled = false;
            }
            else if (state == "busy")
            {
                control.Classes.Add("busy");
                control.IsEnabled = false;
            }
            else if (state.Length > 0)
            {
                ((IPseudoClasses)control.Classes).Add(state);
            }

            return control;
        }

        static Button Button(string classes, object content)
        {
            var button = new Button { Content = content };
            button.Classes.AddRange(classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return button;
        }

        static Control Busy(string text) => new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { new KpIcon { Icon = "refresh-cw", Size = 14, Classes = { "spinning" } }, new TextBlock { Text = text } },
        };

        (string Name, Func<string, Control> Make)[] rows =
        [
            ("(base)", state => Button(string.Empty, state == "busy" ? Busy("Checking…") : "Edit")),
            ("primary", state => Button("primary", state == "busy" ? Busy("Creating link…") : "Copy")),
            ("ghost", state => Button("ghost", "Cancel")),
            ("quiet", state => Button("quiet", new StackPanel { Children = { new TextBlock { Text = "Ask every time" }, new KpIcon { Icon = "chevron-down", Classes = { "chevron" } } } })),
            ("danger", state => Button("danger", "Delete for good")),
            ("danger sm", state => Button("danger sm", "Revoke")),
            ("link", state => Button("link", "Learn more")),
            ("icon", state => Button("icon ghost", new KpIcon { Icon = "star", Size = 16 })),
            ("icon sm", state => Button("icon ghost sm", new KpIcon { Icon = "eye", Size = 14 })),
            ("icon xs", state => Button("icon ghost xs", new KpIcon { Icon = "x" })),
            ("more", state => Button("more", new KpIcon { Icon = "ellipsis", Size = 16 })),
            ("sm / lg", state => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { InState(Button("sm", "Small"), state), InState(Button("lg primary", "Large"), state) } }),
            ("segment", state => new Border { Classes = { "segmented" }, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { new RadioButton { Content = "All", IsChecked = true, Classes = { "segment" } }, InState(new RadioButton { Content = "You", Classes = { "segment" } }, state) } } }),
            ("switch", state => new ToggleSwitch { IsChecked = true }),
            ("checkbox", state => new CheckBox { IsChecked = true, Content = "Digits" }),
            ("radio", state => new RadioButton { IsChecked = true, Content = "Keep it" }),
            ("list row", state => new ListBox { Classes = { "nav" }, Width = 140, ItemsSource = new[] { "All items" } }),
            ("menu item", state => new MenuItem { Header = "Rename…", Width = 140 }),
        ];

        var grid = new Grid { Margin = new Thickness(32, 28), ColumnSpacing = 16, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition(96, GridUnitType.Pixel));

        foreach (var state in states)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(150, GridUnitType.Pixel));
        }

        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));

        foreach (var (state, column) in states.Select((state, index) => (state, index + 1)))
        {
            var head = new TextBlock { Text = state.Length == 0 ? "rest" : state.TrimStart(':'), Classes = { "label" } };
            Grid.SetColumn(head, column);
            grid.Children.Add(head);
        }

        foreach (var ((name, make), row) in rows.Select((entry, index) => (entry, index + 1)))
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = name, Classes = { "mono", "muted" }, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(label, row);
            grid.Children.Add(label);

            foreach (var (state, column) in states.Select((state, index) => (state, index + 1)))
            {
                var control = make(state);

                if (state == "busy" && control is not Avalonia.Controls.Button)
                {
                    continue;
                }

                var cell = control is StackPanel or Border || (control is ListBox && state != ":disabled") ? control : InState(control, state);
                cell.HorizontalAlignment = HorizontalAlignment.Left;
                cell.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
            }
        }

        var window = new Window { Width = _width * InterfaceZoom.Factor, Height = 900 * InterfaceZoom.Factor, Content = new ZoomFrame(new ScrollViewer { Content = grid }) };
        window.Show();
        WindowInput.Drain();

        foreach (var list in grid.Children.OfType<ListBox>().Where(list => states[Grid.GetColumn(list) - 1] is ":pointerover" or ":pressed" or ":focus-visible"))
        {
            ((IPseudoClasses)list.ContainerFromIndex(0)!.Classes).Add(states[Grid.GetColumn(list) - 1]);
        }

        Save(window, output, "92b-component-states", sheet: true);
        window.Close();
    }

    /// <summary>A button's menu open, as the window draws it and as the menu's own window does.</summary>
    private static void SaveMenu(Window window, string button, string output, string name, Action<Window, string>? check = null)
    {
        // A size set just before is laid out first, so the menu opens where the button now is, as it does under a person's click.
        WindowInput.Drain();
        var (menu, drawn) = Menus.Open(window.GetVisualDescendants().OfType<Button>().Single(control => control.Name == button && control.IsEffectivelyVisible));

        // A menu that grows in runs on the render clock's real time, which forced ticks barely move, so its frame waits it out.
        if (menu.FlyoutPresenterClasses.Contains("new-item"))
        {
            Menus.WaitOutTheEntrance();
        }

        Save(window, output, name);
        Save(drawn, output, $"{name}-popup");
        check?.Invoke(window, name);
        menu.Hide();
        WindowInput.Drain();
        Menus.WaitOutTheExit(menu);
    }

    /// <summary>A combo box's list opened, drawn with the window and on its own, as a person sees it after clicking.</summary>
    private static void SaveDropDown(Window window, string box, string output, string name)
    {
        WindowInput.Drain();
        var combo = window.GetVisualDescendants().OfType<ComboBox>().Single(control => control.Name == box);
        combo.IsDropDownOpen = true;
        WindowInput.Drain();
        Save(window, output, name);

        if (combo.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().FirstOrDefault()?.Child is { } list && TopLevel.GetTopLevel(list) is { } drawn and not Window)
        {
            Save(drawn, output, $"{name}-popup");
        }

        combo.IsDropDownOpen = false;
        WindowInput.Drain();
    }

    /// <summary>Presses a value's copy icon as a click does, by the value's name or automation id, and waits out the toast's fade.</summary>
    private static void PressValue(Window window, string name)
    {
        var value = window.GetVisualDescendants().OfType<CopyableValue>()
            .First(control => control.IsEffectivelyVisible && (control.Name == name || Avalonia.Automation.AutomationProperties.GetAutomationId(control) == name));
        value.Copy();
        WindowInput.Drain();
        LetTheToastFadeIn();
    }

    /// <summary>The generator popover enters over 150 ms and leaves over 100 ms of the render clock's real time, as the toast fades in, so a frame waits it out.</summary>
    private static void LetThePopoverSettle()
    {
        WindowInput.Drain();
        Thread.Sleep(TimeSpan.FromMilliseconds(200));
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        WindowInput.Drain();
    }

    /// <summary>The clipboard toast's fade runs on the render clock's real time, which forced ticks barely move, so its frame waits it out.</summary>
    private static void LetTheToastFadeIn()
    {
        Thread.Sleep(TimeSpan.FromMilliseconds(250));
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        WindowInput.Drain();
    }

    /// <summary>Draws the window and checks the frame; writes it to a file unless a walk for reach is under way, which keeps no frame.</summary>
    /// <param name="window">The window to draw.</param>
    /// <param name="output">The folder, which a walk for reach only names in its messages.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="sheet">Whether the frame is a sheet of components side by side rather than one view, which neither the accent rule nor the reach check applies to.</param>
    /// <param name="over">Menus open over the window, each drawn in a window of its own, which the frame and its words take at their place, as the screen shows them.</param>
    internal static void Save(TopLevel window, string output, string name, bool sheet = false, IReadOnlyList<TopLevel>? over = null)
    {
        var walkingForReach = CutOff is not null;

        // A file keeps the text as the window draws it, so only a walk switches to the grayscale text the accent check reads before it draws.
        if (walkingForReach && !sheet)
        {
            AccentElements.DrawTextInGrayscale(window);
        }

        WindowInput.Drain();

        // Enough render ticks for every 120-200ms transition to finish, so no frame is mid-fade.
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(30);
        WindowInput.Drain();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);

        if (!walkingForReach && output != NoExport)
        {
            if (over is { Count: > 0 })
            {
                using var composed = Composed(window, frame, over);
                composed.Save(Path.Combine(output, name + ".png"), PngBitmapEncoderOptions.Default);
            }
            else
            {
                frame.Save(Path.Combine(output, name + ".png"), PngBitmapEncoderOptions.Default);
            }

            // Its words beside it, which the visual diff compares with the drawing's where a stroke can't tell them apart.
            if (!sheet)
            {
                File.WriteAllLines(Path.Combine(output, name + ".text"), ShownText.Lines(window, over));
            }
        }

        if (!sheet)
        {
            AccentElements.AssertOnePerForm(window, frame, $"{Path.GetFileName(output)}/{name}");
            CutOff?.AddRange(ReachableControls.Problems(window).Concat(LabelledFields.Problems(window)).Concat(RepeatedViews.Problems(window)).Concat(ButtonRoom.Problems(window)).Select(problem => $"{name}: {problem}"));
            EachFrame?.Invoke(window, name);
        }
    }

    // The window's frame with each menu's frame drawn over it where the menu stands on the screen.
    private static RenderTargetBitmap Composed(TopLevel window, Bitmap frame, IReadOnlyList<TopLevel> over)
    {
        var composed = new RenderTargetBitmap(frame.PixelSize, frame.Dpi);
        var scale = frame.Dpi.X / 96;

        using (var context = composed.CreateDrawingContext())
        {
            context.DrawImage(frame, new Rect(frame.Size));

            foreach (var menu in over)
            {
                using var drawn = menu.CaptureRenderedFrame();

                if (drawn is not null)
                {
                    // A card's window draws its shadow band around the card, which a neighbouring card's would cover: only the card is taken.
                    var band = menu is Keypaste.Desktop.Views.Cards.PromptWindow prompt ? prompt.ShadowBand * scale : default;
                    var at = OffsetIn(window, menu) * scale;
                    var card = new Rect(drawn.Size).Deflate(band);
                    context.DrawImage(drawn, card, card.Translate(new Vector(at.X, at.Y)));
                }
            }
        }

        return composed;
    }

    /// <summary>Where a menu's own window stands in the window it opened over, in the window's units.</summary>
    internal static Point OffsetIn(TopLevel window, TopLevel menu) =>
        menu.PointToScreen(default) is var menuAt && window.PointToScreen(default) is var windowAt
            ? new Point(menuAt.X - windowAt.X, menuAt.Y - windowAt.Y) / window.RenderScaling
            : default;

    // A wait or an error a frame cannot hold still by running it: drawn from the state its view reads.
    private static void SetDrawnState(object model, string property, object? value) =>
        model.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(model, value);

    // The check runs silently after connecting, so a frame draws the one line it ends with.
    private static void DrawCheckResults(Window window, string output, ConnectClientViewModel pane)
    {
        SetDrawnState(pane, nameof(pane.Reaches), true);
        SetDrawnState(pane, nameof(pane.CheckMessage), "Cursor can reach keypaste.");
        Save(window, output, "24b-agents-connect-reaches");

        SetDrawnState(pane, nameof(pane.Reaches), false);
        SetDrawnState(pane, nameof(pane.CheckMessage), "Cursor can't reach keypaste: the vault is locked. Add it again, then restart Cursor.");
        Save(window, output, "24c-agents-connect-unreachable");
        SetDrawnState(pane, nameof(pane.CheckMessage), string.Empty);
    }

    private static string Slug(string title) => title.ToLowerInvariant().Replace(' ', '-');

    /// <summary>A browser that opens nothing, so a drawn Get the installer has something to offer.</summary>
    private sealed class DrawnWebLauncher : IWebLauncher
    {
        public Task<bool> OpenAsync(Uri address) => Task.FromResult(true);
    }

    /// <summary>A vault that looks lived in: logins in groups, and projects whose keys are fields of tagged entries.</summary>
    /// <summary>An in-memory updater whose download can pause at a measured percentage until <see cref="Finish"/>.</summary>
    private sealed class RenderedUpdater : IAppUpdater
    {
        private readonly TaskCompletionSource<Core.Updates.UpdateInstall> _prepared = new();

        internal Core.Updates.UpdateRefusal? Refusal { get; init; }

        internal void Finish() => _prepared.SetResult(Core.Updates.UpdateInstall.Ready((_, _) => { }));

        public Infrastructure.SemanticVersion Running { get; init; } = Infrastructure.SemanticVersion.TryParse("1.0.0", out var running) ? running : default;

        internal Core.Updates.UpdateFeed? Offer { get; init; } = new(
            Infrastructure.SemanticVersion.TryParse("1.0.1", out var offered) ? offered : default,
            "Quick search opens from any app, and the idle lock keeps its time across a sleep.");

        internal double? Downloading { get; init; } = 0.45;

        public Task<Core.Updates.UpdateCheck> CheckAsync(CancellationToken ct) =>
            Task.FromResult(new Core.Updates.UpdateCheck(true, Offer, Offer ?? new Core.Updates.UpdateFeed(Running, null)));

        public Task<Core.Updates.UpdateInstall> PrepareAsync(Core.Updates.UpdateFeed offer, IProgress<Core.Updates.UpdateProgress>? progress, CancellationToken ct)
        {
            if (Refusal is { } refusal)
            {
                return Task.FromResult(Core.Updates.UpdateInstall.Refused(refusal));
            }

            if (Downloading is not { } fraction)
            {
                return Task.FromResult(Core.Updates.UpdateInstall.Ready((_, _) => { }));
            }

            progress?.Report(new Core.Updates.UpdateProgress(Core.Updates.UpdateStage.Downloading, fraction));
            return _prepared.Task.WaitAsync(ct);
        }

        public void ClearStaging()
        {
        }

        public void Dispose()
        {
        }
    }

    /// <summary>The vault most screens draw: the same items, IDs and times on every build, so an export changes only the images of screens that changed.</summary>
    internal sealed class DemoVault : IDisposable
    {
        /// <summary>When every item was last written, a day before the app's clock starts.</summary>
        internal static readonly DateTime WrittenAt = AppClock.Start.UtcDateTime.AddDays(-1);

        private const int _idSeed = 2026;

        private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-screens-").FullName;

        internal DemoVault()
        {
            Path = System.IO.Path.Combine(_directory, "acme.kdbx");
            Fill(Path);
            Steady(Path);
            WriteActivity(_directory);
        }

        internal string Path { get; }

        internal string Home => _directory;

        private static void Fill(string path)
        {
            using var vault = ClaimedVault.Create(path, _master);
            vault.AddEntry(new VaultEntry { Title = "github", Username = "maya@acme.dev", Password = "demo-gh-7Hq2x", Url = "https://github.com", GroupPath = "Work" });
            vault.SetFields(new EntryName("Work", "github"), [new FieldWrite("GITHUB_TOKEN", "demo-ghp-4f2a9c"), new FieldWrite("Region", "eu-west-1", Protect: false)]);
            vault.AddTag(new EntryName("Work", "github"), "env:acme-api:prod");
            vault.AddTag(new EntryName("Work", "github"), "work");
            vault.AddEntry(new VaultEntry { Title = "aws-console", Username = "maya.ortiz", Password = "demo-aws-51Nf", Url = "https://console.aws.amazon.com", GroupPath = "Work" });
            vault.AddEntry(new VaultEntry { Title = "linear", Username = "maya@acme.dev", Password = "demo-lin-a91K", Url = "https://linear.app", GroupPath = "Work", Notes = "Workspace admin.\nLINEAR_API_KEY=demo-lin-api-5c2e" });
            vault.AddEntry(new VaultEntry { Title = "gmail", Username = "maya@example.com", Password = "demo-gm-3a11", Url = "https://mail.google.com", GroupPath = "Personal" });
            vault.AddEntry(new VaultEntry { Title = "home wifi", Password = "demo-wifi-f3a9", Notes = "Router in the hall cupboard.", GroupPath = "Personal" });

            foreach (var key in new[] { "DATABASE_URL", "STRIPE_SECRET_KEY", "OPENAI_API_KEY", "REDIS_URL", "JWT_SIGNING_KEY", "SENTRY_DSN" })
            {
                ProjectVariables.Set(vault, "acme-api", key, "demo-" + key.ToLowerInvariant());
            }

            foreach (var key in new[] { "NEXT_PUBLIC_API", "VERCEL_TOKEN" })
            {
                ProjectVariables.Set(vault, "acme-web", key, "demo-" + key.ToLowerInvariant());
            }

            // A project's environments: staging and prod beside dev, with every state the matrix draws: an expired
            // staging key on an entry of its own, a staging value reused from dev, and a key prod lacks.
            foreach (var key in new[] { "DATABASE_URL", "STRIPE_SECRET_KEY", "REDIS_URL", "JWT_SIGNING_KEY", "SENTRY_DSN" })
            {
                ProjectVariables.Set(vault, "acme-api", "staging", key, key switch
                {
                    "REDIS_URL" => "demo-redis_url",
                    "DATABASE_URL" => "postgres://api:demo-staging-pass@db.staging.acme.internal:5432/api",
                    _ => "demo-staging-" + key.ToLowerInvariant(),
                });
            }

            vault.AddEntry(new VaultEntry { Title = _openAi.Title, Username = "maya@acme.dev", Password = "demo-openai-login", Url = "https://platform.openai.com", GroupPath = _openAi.GroupPath });
            vault.SetFields(_openAi, [new FieldWrite("OPENAI_API_KEY", "demo-staging-openai_api_key")]);
            vault.AddTag(_openAi, "env:acme-api:staging");
            vault.SetExpiryUnchecked(_openAi, new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero));

            foreach (var key in new[] { "DATABASE_URL", "STRIPE_SECRET_KEY", "REDIS_URL", "JWT_SIGNING_KEY", "SENTRY_DSN" })
            {
                ProjectVariables.Set(vault, "acme-api", "prod", key, "demo-prod-" + key.ToLowerInvariant());
            }

            vault.Save();
        }

        /// <summary>
        /// Gives each item an ID from a fixed seed and the times <see cref="WrittenAt"/>, its revisions a minute apart before
        /// it, in place of the fresh IDs and the real clock the vault wrote; the file is rewritten as another KeePass program would.
        /// </summary>
        private static void Steady(string path) =>
            ForeignEdit.InFile(path, _master, database =>
            {
                var ids = new Random(_idSeed);

                foreach (var entry in database.RootGroup.GetEntries(true))
                {
                    var id = new byte[16];
                    ids.NextBytes(id);
                    entry.SetUuid(new KeePassLib.PwUuid(id), true);
                    Stamp(entry, WrittenAt);

                    for (uint i = 0; i < entry.History.UCount; i++)
                    {
                        Stamp(entry.History.GetAt(i), WrittenAt.AddMinutes(i - (double)entry.History.UCount));
                    }
                }
            });

        private static void Stamp(KeePassLib.PwEntry entry, DateTime at)
        {
            entry.CreationTime = at;
            entry.LastModificationTime = at;
            entry.LastAccessTime = at;
            entry.LocationChanged = at;
        }

        /// <summary>A morning of audit records, written through the real writer so the chain verifies.</summary>
        private static void WriteActivity(string home)
        {
            var clock = new ManualClock(new DateTimeOffset(2026, 7, 27, 18, 2, 17, TimeSpan.Zero));
            Assert.True(AuditLog.TryOpen(KeypasteHome.AuditPath(home), clock, out var log, out var error), error);

            using (log)
            {
                void Write(TimeSpan after, AuditRecord record)
                {
                    clock.Advance(after);
                    Assert.True(log.TryAppend(record, out var failure), failure);
                }

                var claude = new AuditClient(AuditActor.Agent, "claude-code", "1.0.43", null);
                var cursor = new AuditClient(AuditActor.Agent, "cursor", "1.2.4", null);

                static AuditRecord Credential(AuditClient client, string entry, string field, AuditDecision decision, AuditMethod method, string reason, int? seconds = null, string asked = "Run the database migration for the api service.") => new()
                {
                    Tool = "request_credential",
                    Client = client,
                    Args = AuditArgs.ForCredentialRequest(entry, field, asked),
                    Decision = decision,
                    Method = method,
                    Reason = reason,
                };

                Write(TimeSpan.Zero, Credential(cursor, "Work/linear", "password", AuditDecision.Granted, AuditMethod.Prompt, "approved once", 0, "Sign in to Linear to file the bug."));
                Write(new TimeSpan(13, 37, 55), new AuditRecord
                {
                    Tool = "list_entry_names",
                    Client = claude,
                    Decision = AuditDecision.Granted,
                    Method = AuditMethod.Exposure,
                    Reason = "listed 3 item names",
                });
                Write(TimeSpan.FromSeconds(41), Credential(claude, "env/acme-api/.env", "DATABASE_URL", AuditDecision.Granted, AuditMethod.Prompt, "approved for 1 hour", 3600));
                Write(TimeSpan.FromMinutes(17), new AuditRecord
                {
                    Tool = "run",
                    Client = claude,
                    Args = AuditArgs.ForRun(null, "Run the migration."),
                    Decision = AuditDecision.Granted,
                    Method = AuditMethod.AlwaysAllowed,
                    Reason = "released without asking: a person always allowed this item for claude-code",
                    Entries = ["env/acme-api/.env"],
                    Command = "npm run migrate",
                });
                Write(TimeSpan.FromMinutes(2), Credential(claude, "env/acme-api/.env", "DATABASE_URL", AuditDecision.Granted, AuditMethod.AlwaysAllowed, "released without asking: a person always allowed this item for claude-code", asked: "Print the connection string so I can check it."));
                Write(TimeSpan.FromMinutes(2), Credential(cursor, "Work/aws-console", "password", AuditDecision.Denied, AuditMethod.Prompt, "the person denied it"));
                Write(TimeSpan.FromMinutes(11), new AuditRecord
                {
                    Tool = "share",
                    Client = new AuditClient(AuditActor.Person, "keypaste share", "1.0.0", null),
                    Args = new AuditArgs { Entry = "env/acme-api/.env", Field = "STRIPE_SECRET_KEY" },
                    Decision = AuditDecision.Granted,
                    Method = AuditMethod.ShareCreated,
                    Reason = "share 3a11: 1 view, expires 2026-07-29T08:30:53Z, to maya@acme.dev, passphrase",
                });
                Write(TimeSpan.FromMinutes(14), Credential(cursor, "env/acme-web/.env", "VERCEL_TOKEN", AuditDecision.Denied, AuditMethod.TimedOut, "nobody answered within 60 seconds"));
                Write(TimeSpan.FromMinutes(20), Credential(claude, "Work/github", "username", AuditDecision.Granted, AuditMethod.Automatic, "released without asking: claude-code's mode for this item is Automatic"));
                Write(TimeSpan.FromMinutes(3), new AuditRecord
                {
                    Tool = "run",
                    Client = new AuditClient(AuditActor.Agent, "windsurf-cascade-background-agent", "0.9.2", null),
                    Args = AuditArgs.ForRun("env/acme-api-background-worker-queue/staging", "Run the nightly re-index."),
                    Decision = AuditDecision.Granted,
                    Method = AuditMethod.Prompt,
                    Reason = "approved once",
                    Entries = ["env/acme-api/OPENAI_API_KEY_FOR_EMBEDDINGS", "env/acme-api/JWT_SIGNING_KEY", "env/acme-api/SENTRY_DSN"],
                });

                // The person in their browser: a page's lookup, which the screen hides until asked, and the fill it led to.
                var chrome = Core.Browser.BrowserIdentity.ChromeWebStore;
                Write(TimeSpan.FromMinutes(6), RequestRecords.Browser(chrome, "Chrome on studio", BrowserAct.List, AuditDecision.Granted, AuditMethod.Exposure, "listed 1 login(s) by name, no password, on https://linear.app", null, null));
                Write(TimeSpan.FromSeconds(4), RequestRecords.BrowserFill(chrome, "Chrome on studio", new EntryName("Work", "linear"), "https://linear.app", AuditDecision.Granted, AuditMethod.Picked, "you picked it in the page", null, null));
            }
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
