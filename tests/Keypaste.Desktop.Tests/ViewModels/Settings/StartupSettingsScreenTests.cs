using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Login;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.ViewModels.Settings;
using Xunit;

namespace Keypaste.Desktop.Tests.ViewModels.Settings;

/// <summary>Settings › General › Window: staying in the menu bar or tray, minimizing into the tray, and opening at login.</summary>
[Trait("Level", "Integration")]
public sealed class StartupSettingsScreenTests
{
    private readonly SaidNotices _said = new();

    [Fact]
    public void The_tray_is_on_by_default_except_on_Linux_where_it_is_opt_in()
    {
        using var fixture = new TempVault();

        Assert.Equal(!OperatingSystem.IsLinux(), new DesktopPreferences(fixture.Home).StaysInTray);
    }

    [Fact]
    public void Choosing_the_tray_survives_a_restart_and_reaches_what_follows_it_at_once()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var preferences = new DesktopPreferences(fixture.Home);
        var changes = 0;
        preferences.Changed += (_, _) => changes++;

        using (var screen = new SettingsViewModel(session, fixture.Home, preferences))
        {
            screen.StayInTray = !preferences.StaysInTray;
        }

        var chosen = preferences.StaysInTray;
        Assert.Equal(1, changes);
        Assert.Equal(chosen, new DesktopPreferences(fixture.Home).StaysInTray);
        Assert.Equal(chosen, AppSettings.Load(KeypasteHome.SettingsPath(fixture.Home)).StayInTray);
    }

    [Fact]
    public async Task Open_at_login_writes_and_removes_the_platform_entry()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var login = new FakeLoginItem();
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home)) { Login = new LoginPreference(fixture.Home, login), Toast = _said.Tell };

        await screen.LoginWork;
        Assert.True(screen.OpenAtLoginSupported);
        Assert.False(screen.OpenAtLogin);

        screen.OpenAtLogin = true;
        await screen.LoginWork;
        Assert.True(login.IsEnabled);
        Assert.True(screen.OpenAtLogin);

        screen.OpenAtLogin = false;
        await screen.LoginWork;
        Assert.False(login.IsEnabled);
        Assert.False(screen.OpenAtLogin);
        Assert.Empty(_said.All);

        // A terminal's keypaste use can write app.toml again after it was deleted.
        File.Delete(KeypasteHome.SettingsPath(fixture.Home));
        Assert.Equal(ChooseOutcome.Chosen, ChosenVault.Choose(fixture.Home, fixture.Path_, onlyIfNone: false));
        Assert.False(new DesktopPreferences(fixture.Home).IsUnread);
        var next = new LoginPreference(fixture.Home, login);
        Assert.False(await next.StartAsync(_installed, atLogin: false, settingsReadable: true));
        Assert.False(login.IsEnabled);
    }

    private static readonly InstallRoute _installed = new(InstalledBy.Apt, null, null);

    [Fact]
    public async Task A_refusal_at_first_start_is_said_only_beside_the_switch_and_a_manual_change_can_still_work()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var item = new FakeLoginItem { Refuses = true };
        var login = new LoginPreference(home.Path, item);
        await login.StartAsync(_installed, atLogin: false, settingsReadable: true);
        using var screen = new SettingsViewModel(session, home.Path, new DesktopPreferences(home.Path)) { Login = login, Toast = _said.Tell };
        await screen.LoginWork;

        Assert.False(screen.OpenAtLogin);
        Assert.Contains("could not add", screen.OpenAtLoginNote, StringComparison.Ordinal);
        Assert.Empty(_said.All);
        item.Refuses = false;
        screen.OpenAtLogin = true;
        await screen.LoginWork;
        Assert.True(screen.OpenAtLogin);
        Assert.False(screen.HasOpenAtLoginNote);
        Assert.Empty(_said.All);
    }

    [Fact]
    public async Task Settings_waits_for_the_first_attempt_and_follows_a_change_in_the_system()
    {
        using var home = new TempHome();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var item = new FakeLoginItem();
        var login = new LoginPreference(home.Path, item);
        var started = login.StartAsync(_installed, atLogin: false, settingsReadable: true);
        using var screen = new SettingsViewModel(session, home.Path, new DesktopPreferences(home.Path)) { Login = login, Toast = _said.Tell };
        await started;
        await screen.LoginWork;
        Assert.True(screen.OpenAtLogin);
        Assert.True(item.Disable());
        screen.RefreshLogin();
        await screen.LoginWork;
        Assert.False(screen.OpenAtLogin);
        Assert.Empty(_said.All);
    }

    /// <summary>macOS's Login Items can hold a registered app until the person allows it there, so Settings shows it on and says where to allow it.</summary>
    [Fact]
    public async Task An_entry_waiting_for_the_systems_yes_shows_on_and_says_where_to_allow_it()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var login = new FakeLoginItem { Approves = false };
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home)) { Login = new LoginPreference(fixture.Home, login), Toast = _said.Tell };
        await screen.LoginWork;
        Assert.False(screen.HasOpenAtLoginNote);

        screen.OpenAtLogin = true;
        await screen.LoginWork;

        Assert.True(screen.OpenAtLogin, "a registered entry waiting for approval read as off");
        Assert.True(screen.HasOpenAtLoginNote);
        Assert.Contains("System Settings › General › Login Items", screen.OpenAtLoginNote, StringComparison.Ordinal);
        Assert.Empty(_said.All);

        screen.OpenAtLogin = false;
        await screen.LoginWork;
        Assert.False(screen.OpenAtLogin);
        Assert.False(screen.HasOpenAtLoginNote);
    }

    [Fact]
    public async Task An_entry_that_cannot_be_written_stays_off_and_says_so()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home))
        {
            Login = new LoginPreference(fixture.Home, new FakeLoginItem { Refuses = true }),
            Toast = _said.Tell,
        };
        await screen.LoginWork;

        screen.OpenAtLogin = true;
        await screen.LoginWork;

        Assert.False(screen.OpenAtLogin);
        Assert.Contains("could not add", _said.Last, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_copy_in_a_temporary_location_stays_off_and_says_to_move_it_to_Applications()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home))
        {
            Login = new LoginPreference(fixture.Home, new FakeLoginItem { RunsFromTemporaryLocation = true }),
            Toast = _said.Tell,
        };
        await screen.LoginWork;

        screen.OpenAtLogin = true;
        await screen.LoginWork;

        Assert.False(screen.OpenAtLogin);
        Assert.Contains("Move keypaste to Applications", _said.Last, StringComparison.Ordinal);
        Assert.Equal(LoginChange.Added, LoginDefault.Apply(fixture.Home, _installed, new FakeLoginItem()));
    }

    [Fact]
    public void With_no_login_mechanism_the_row_is_not_offered()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home));

        Assert.False(screen.OpenAtLoginSupported);
        screen.OpenAtLogin = true;
        Assert.False(screen.OpenAtLogin);
    }

    private sealed class FakeLoginItem : ILoginItem
    {
        internal bool Refuses { get; set; }

        public bool RunsFromTemporaryLocation { get; init; }

        internal bool Approves { get; init; } = true;

        public bool IsEnabled { get; private set; }

        public bool AwaitsApproval { get; private set; }

        public bool Enable()
        {
            var registered = !Refuses && !RunsFromTemporaryLocation;
            IsEnabled = registered && Approves;
            AwaitsApproval = registered && !Approves;
            return registered;
        }

        public bool Disable()
        {
            IsEnabled = false;
            AwaitsApproval = false;
            return true;
        }
    }
}
