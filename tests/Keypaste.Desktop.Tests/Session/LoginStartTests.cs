using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core.Home;
using Keypaste.Core.Install;
using Keypaste.Core.Login;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>The desktop's first window and the login item, with neither a real display nor a system registration.</summary>
[Collection(nameof(ProcessHomeAccount))]
[Trait("Level", "UI")]
public sealed class LoginStartTests
{
    [Fact]
    public Task Only_after_the_window_opens_and_away_from_its_thread() => HeadlessSession.On(async () =>
    {
        using var vault = new TempVault();
        using var home = new TempHome();
        using var claim = Claim(home);
        using var system = FakeNotifications.NeverAllowed();
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var item = new Login();
        var login = new LoginPreference(home.Path, item);
        using var app = Desktop(home, claim, system, login);
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        WindowInput.Drain();
        Assert.False(item.Enabled);

        lifetime.MainWindow!.Show();
        await ClosingTheMainWindowTests.Until(() => item.Enabled);
        await login.Work;
        Assert.False(item.AskedOnWindowThread);
        Assert.Single(lifetime.Windows);
        Assert.False(app.Authority!.Session.IsUnlocked);
        var root = app.Main!.FindControl<ContentControl>("Root")!;
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(root.Content).DataContext);
        Assert.True(unlock.Offer(vault.Path_));
        foreach (var c in TempVault.Password)
        {
            unlock.Type(c);
        }

        await unlock.UnlockAsync();
        await ClosingTheMainWindowTests.Until(() => root.Content is ShellView);
        var shell = Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(root.Content).DataContext);
        var notice = Assert.Single(shell.Toasts.Shown);
        Assert.Equal(UnlockViewModel.ChosenNotice, notice.Message);
        Assert.Equal("keypaste turned on Open at login. Turn it off in Settings › General.", notice.Details);
        Assert.Empty(system.Posts);
        Assert.Equal(0, system.PermissionAsks);
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task A_request_or_a_failed_removal_never_registers(bool request, bool stayed) => HeadlessSession.On(async () =>
    {
        using var home = new TempHome();
        using var claim = Claim(home);
        using var system = FakeNotifications.NeverAllowed();
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var item = new Login();
        var login = new LoginPreference(home.Path, item);
        using var app = Desktop(home, claim, system, login, stayed);
        app.Launch(lifetime, forRequest: request);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        app.OpenWindow();
        WindowInput.Drain();
        await login.Work;
        Assert.False(item.Enabled);
        Assert.False(File.Exists(Path.Combine(home.Path, KeypasteHome.LoginDefaultFileName)));
    });

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task A_login_itself_or_a_broken_settings_file_uses_up_the_default_without_adding_an_entry(bool loginFlag, bool macEvent) => HeadlessSession.On(async () =>
    {
        using var home = new TempHome();
        using var claim = Claim(home);
        using var system = FakeNotifications.NeverAllowed();
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        if (!loginFlag && !macEvent)
        {
            File.WriteAllText(KeypasteHome.SettingsPath(home.Path), "[[settings]\nhalf an edit");
        }

        var item = new Login();
        var login = new LoginPreference(home.Path, item);
        using var app = Desktop(home, claim, system, login, followStart: macEvent ? tell => tell(StartedBy.Login) : null);
        app.Launch(lifetime, atLogin: loginFlag);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        if (!macEvent)
        {
            lifetime.MainWindow!.Show();
        }

        await ClosingTheMainWindowTests.Until(() => File.Exists(Path.Combine(home.Path, KeypasteHome.LoginDefaultFileName)));
        await login.Work;
        Assert.False(item.Enabled);
        Assert.True(app.Main!.IsVisible);
        Assert.False(app.Authority!.Session.IsUnlocked);
        Assert.Empty(system.Posts);
        Assert.Equal(0, system.PermissionAsks);
    });

    private static AppClaim Claim(TempHome home)
    {
        Assert.True(AppClaim.TryAcquire(home.Path, out var claim));
        return claim;
    }

    private static App Desktop(TempHome home, AppClaim claim, FakeNotifications system, LoginPreference login, bool stayed = false, Action<Action<StartedBy>>? followStart = null) =>
        new()
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = new DesktopPreferences(home.Path),
            RouteFor = () => new InstallRoute(InstalledBy.Apt, null, null),
            Login = login,
            FollowStart = followStart,
            NotRemoved = stayed,
            Claim = claim,
            Notifications = system,
            QuickUnlockKeys = () => null,
            CliLinkFor = () => null,
            BrowserHostsFor = () => new BrowserHostSetup(null, string.Empty),
        };

    private sealed class Login : ILoginItem
    {
        private volatile bool _enabled;

        internal bool Enabled => _enabled;

        internal bool AskedOnWindowThread { get; private set; }

        public bool IsEnabled
        {
            get
            {
                AskedOnWindowThread |= UiThread.IsCurrent;
                return _enabled;
            }
        }

        public bool Enable()
        {
            AskedOnWindowThread |= UiThread.IsCurrent;
            _enabled = true;
            return true;
        }

        public bool Disable() => throw new InvalidOperationException("a first start removed a login item");
    }
}
