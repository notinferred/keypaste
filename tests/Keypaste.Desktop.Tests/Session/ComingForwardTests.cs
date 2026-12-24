using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core.Browser;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Who may bring keypaste in front of an app whose password box has the keyboard: what the person asked for, and never a request of an agent's or
/// a browser's.
/// </summary>
/// <remarks>The system's part is a count here; that macOS then lets keypaste forward shows only in the packaged app.</remarks>
[Trait("Level", "UI")]
public sealed class ComingForwardTests
{
    [Theory]
    [InlineData(AppTray.OpenHeader)]
    [InlineData(AppTray.GenerateHeader)]
    [InlineData(AppTray.SettingsHeader)]
    public Task The_icons_menu_brings_keypaste_forward(string item) => With((running, _) =>
    {
        running.App.Launch(running.Lifetime, background: true);
        Assert.Equal(0, running.Came);

        ClosingTheMainWindowTests.Item(running.App, item).Command!.Press();
        Assert.True(running.App.Main!.IsVisible);
        Assert.Equal(1, running.Came);
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_start_that_shows_the_window_brings_it_forward_once() => With((running, _) =>
    {
        running.App.Launch(running.Lifetime);
        Assert.Equal(0, running.Came);

        running.App.Main!.Show();
        Assert.Equal(1, running.Came);

        running.App.Main.Hide();
        running.App.Main.Show();
        Assert.Equal(1, running.Came);
        return Task.CompletedTask;
    });

    /// <summary>With no menu bar icon a start at login shows the window, and nobody pressed anything.</summary>
    [Fact]
    public Task A_start_at_login_that_shows_the_window_leaves_the_app_in_use_in_front() => With(
        (running, _) =>
        {
            running.App.Launch(running.Lifetime, background: true);
            Assert.Same(running.App.Main, running.Lifetime.MainWindow);
            running.App.Main!.Show();
            Assert.Equal(0, running.Came);
            return Task.CompletedTask;
        },
        tray: false);

    [Fact]
    public Task A_second_start_brings_the_running_one_forward() => With(async (running, home) =>
    {
        running.App.Launch(running.Lifetime, background: true);
        var starting = Task.Run(() => AppClaim.AskToShow(home, TimeSpan.FromSeconds(10), out _), TestContext.Current.CancellationToken);
        await ClosingTheMainWindowTests.Until(() => starting.IsCompleted);
        Assert.True(await starting);
        Assert.True(running.App.Main!.IsVisible);
        Assert.Equal(1, running.Came);
    });

    [Theory]
    [InlineData(BrowserShow.Open)]
    [InlineData(BrowserShow.Unlock)]
    [InlineData(BrowserShow.NewLogin)]
    public Task A_browsers_request_never_does(BrowserShow what) => With(async (running, _) =>
    {
        running.App.Launch(running.Lifetime, background: true);
        var asked = running.App.Vaults!.Pairings.ShowAsync(what, "agents", NewLoginPage.None, "Chrome", TestContext.Current.CancellationToken);
        await ClosingTheMainWindowTests.Until(() => asked.IsCompleted);
        WindowInput.Drain();
        Assert.Equal(0, running.Came);
    });

    /// <summary>A start for a request that found keypaste closed shows what the request needs, and nobody pressed anything.</summary>
    [Fact]
    public Task A_start_for_a_request_never_does() => With((running, _) =>
    {
        running.App.Launch(running.Lifetime, forRequest: true);
        WindowInput.Drain();
        Assert.Equal(0, running.Came);
        return Task.CompletedTask;
    });

    /// <summary>Outside an app bundle the system is not asked, so the message it sends is a Dock click.</summary>
    [Fact]
    public Task Where_the_system_was_not_asked_its_message_opens_the_window() => With(
        (running, _) =>
        {
            running.App.Launch(running.Lifetime, background: true);
            running.App.OpenWindowAtPersonsAct();
            running.App.Main!.Hide();
            running.App.OnActivated(null, new ActivatedEventArgs(ActivationKind.Reopen));
            Assert.True(running.App.Main.IsVisible);
            return Task.CompletedTask;
        },
        opens: false);

    private static Task With(Func<Running, string, Task> test, bool tray = true, bool opens = true) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        Assert.True(AppClaim.TryAcquire(fixture.Home, out var claim));
        using var held = claim;
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        var running = new Running { Lifetime = lifetime };
        using var app = running.App = new App
        {
            Claim = claim,
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = ClosingTheMainWindowTests.Tray(fixture, tray),
            QuickUnlockKeys = () => null,
            OpenAgain = () =>
            {
                running.Came++;
                return opens;
            },
        };
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        await test(running, fixture.Home);
    });

    private sealed class Running
    {
        internal required ClassicDesktopStyleApplicationLifetime Lifetime { get; init; }

        internal App App { get; set; } = null!;

        internal int Came { get; set; }
    }
}
