using Keypaste.Core.Home;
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
    public void Minimizing_to_the_tray_is_off_by_default_and_offered_on_Windows_and_Linux()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var preferences = new DesktopPreferences(fixture.Home);
        using var screen = new SettingsViewModel(session, fixture.Home, preferences);

        Assert.False(screen.MinimizeToTray);
        Assert.False(preferences.MinimizesToTray);
        Assert.Equal(OperatingSystem.IsWindows() || OperatingSystem.IsLinux(), screen.MinimizeToTraySupported);
    }

    [Fact]
    public void Minimizing_to_the_tray_survives_a_restart_and_acts_only_while_keypaste_stays_in_the_tray()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var preferences = new DesktopPreferences(fixture.Home);

        using (var screen = new SettingsViewModel(session, fixture.Home, preferences))
        {
            screen.StayInTray = true;
            screen.MinimizeToTray = true;
            Assert.Equal(DesktopPreferences.OffersMinimizeToTray, preferences.MinimizesToTray);

            screen.StayInTray = false;
            Assert.False(preferences.MinimizesToTray);
            Assert.True(screen.MinimizeToTray);
        }

        var restarted = new DesktopPreferences(fixture.Home);
        Assert.True(restarted.Current.MinimizeToTray);
        Assert.True(AppSettings.Load(KeypasteHome.SettingsPath(fixture.Home)).MinimizeToTray);
    }

    [Fact]
    public void Open_at_login_writes_and_removes_the_platform_entry()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var login = new FakeLoginItem();
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home)) { Login = login, Toast = _said.Tell };

        Assert.True(screen.OpenAtLoginSupported);
        Assert.False(screen.OpenAtLogin);

        screen.OpenAtLogin = true;
        Assert.True(login.IsEnabled);
        Assert.True(screen.OpenAtLogin);

        screen.OpenAtLogin = false;
        Assert.False(login.IsEnabled);
        Assert.False(screen.OpenAtLogin);
        Assert.Empty(_said.All);
    }

    /// <summary>macOS's Login Items can hold a registered app until the person allows it there, so Settings shows it on and says where to allow it.</summary>
    [Fact]
    public void An_entry_waiting_for_the_systems_yes_shows_on_and_says_where_to_allow_it()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        var login = new FakeLoginItem { Approves = false };
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home)) { Login = login, Toast = _said.Tell };
        Assert.False(screen.HasOpenAtLoginNote);

        screen.OpenAtLogin = true;

        Assert.True(screen.OpenAtLogin, "a registered entry waiting for approval read as off");
        Assert.True(screen.HasOpenAtLoginNote);
        Assert.Contains("System Settings › General › Login Items", screen.OpenAtLoginNote, StringComparison.Ordinal);
        Assert.Empty(_said.All);

        screen.OpenAtLogin = false;
        Assert.False(screen.OpenAtLogin);
        Assert.False(screen.HasOpenAtLoginNote);
    }

    [Fact]
    public void An_entry_that_cannot_be_written_stays_off_and_says_so()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home))
        {
            Login = new FakeLoginItem { Refuses = true },
            Toast = _said.Tell,
        };

        screen.OpenAtLogin = true;

        Assert.False(screen.OpenAtLogin);
        Assert.Contains("could not add", _said.Last, StringComparison.Ordinal);
    }

    [Fact]
    public void A_copy_in_a_temporary_location_stays_off_and_says_to_move_it_to_Applications()
    {
        using var fixture = new TempVault();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock());
        using var screen = new SettingsViewModel(session, fixture.Home, new DesktopPreferences(fixture.Home))
        {
            Login = new FakeLoginItem { RunsFromTemporaryLocation = true },
            Toast = _said.Tell,
        };

        screen.OpenAtLogin = true;

        Assert.False(screen.OpenAtLogin);
        Assert.Contains("Move keypaste to Applications", _said.Last, StringComparison.Ordinal);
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
        internal bool Refuses { get; init; }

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
