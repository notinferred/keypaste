using System.Reflection;
using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core.Browser;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The running app sets up a browser keypaste's extension is installed in, and says once, in a notification, when another
/// program takes keypaste's place there (THREATS.md T-49); an app that is not the home's own sets nothing up.
/// </summary>
[Trait("Level", "UI")]
public sealed class BrowserTakenTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly TempBrowserHosts _browsers = new();
    private readonly ManualClock _clock = new();

    public void Dispose() => _browsers.Dispose();

    [Fact]
    public Task The_app_sets_up_a_browser_and_says_once_when_another_program_takes_its_place() =>
        HeadlessSession.On(() =>
        {
            _browsers.Profile(HostBrowser.Edge, withExtension: true);
            using var system = new FakeNotifications { Answers = SystemAnswer.Accepts };
            using var home = new TempHome();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = App(home, claim, system, setsUp: true);
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            _clock.Advance(TimeSpan.Zero);
            Until(() => _browsers.Hosts().Read(HostBrowser.Edge).State == HostState.Keypaste, "the app never set Edge up");

            _browsers.PlantOther(HostBrowser.Edge, "/opt/other/host");
            _clock.Advance(BrowserHostWatch.Every);
            Until(() => system.Posts.Count == 1, "the app never said another program took Edge");
            Assert.Same(SystemNotice.BrowserTaken, system.Posts[0].Notice);

            _clock.Advance(BrowserHostWatch.Every);
            _clock.Advance(BrowserHostWatch.Every);
            WindowInput.Drain();
            Assert.Single(system.Posts);
            Assert.Equal(HostState.Other, _browsers.Hosts().Read(HostBrowser.Edge).State);
        });

    [Fact]
    public Task An_app_not_told_to_sets_up_no_browser() =>
        HeadlessSession.On(() =>
        {
            _browsers.Profile(HostBrowser.Edge, withExtension: true);
            using var home = new TempHome();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = App(home, claim, new NoSystemNotifications(), setsUp: false);
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            _clock.Advance(BrowserHostWatch.Every);
            WindowInput.Drain();

            Assert.Equal(HostState.NotSetUp, _browsers.Hosts().Read(HostBrowser.Edge).State);
        });

    private App App(TempHome home, AppClaim claim, ISystemNotifications notifications, bool setsUp)
    {
        var preferences = new DesktopPreferences(home.Path);
        preferences.Update(AppSettings.Default with { StayInTray = true, CloseAsked = true });

        return new App
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = preferences,
            Claim = claim,
            Notifications = notifications,
            BrowserHostsFor = () => _browsers.Setup,
            SetsUpBrowsers = setsUp,
            Clock = _clock,
        };
    }

    private static AppClaim Claim(TempHome home)
    {
        Assert.True(AppClaim.TryAcquire(home.Path, out var claim));
        return claim;
    }

    private static void Attach(ClassicDesktopStyleApplicationLifetime lifetime)
    {
        var subscribe = typeof(ClassicDesktopStyleApplicationLifetime).GetMethod("SubscribeGlobalEvents", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.True(subscribe is not null, "Avalonia no longer has SubscribeGlobalEvents; attach the lifetime another way");
        subscribe.Invoke(lifetime, null);
    }

    // The UI thread's queue is run between looks, as the posted check and notice need it.
    private static void Until(Func<bool> condition, string message) =>
        Eventually.Holds(
            () =>
            {
                WindowInput.Drain();
                return condition();
            },
            _wait,
            message);
}
