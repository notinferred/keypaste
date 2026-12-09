using System.Net.Sockets;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// With the tray on and the app running in a home, a second start under the same user and home shows the first one's
/// window and exits, and a second start at login exits showing nothing.
/// </summary>
/// <remarks>
/// The first app is composed by <see cref="App.Launch"/> into Avalonia's own lifetime holding the claim
/// <c>Program.Run</c> takes, and the second start is <c>Program.Run</c> itself, given a start that fails the test if
/// it is ever asked to run a second app.
/// </remarks>
[Trait("Level", "UI")]
public sealed class SecondStartTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _settle = TimeSpan.FromMilliseconds(500);

    // Far past _wait, so a start that waits out its time cannot finish within it however long a slow runner stalls (#69).
    private static readonly TimeSpan _outwaited = TimeSpan.FromMinutes(1);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task A_second_start_shows_the_running_apps_window_and_exits() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            Assert.False(app.Main!.IsVisible);

            using var stderr = new StringWriter();
            Assert.Equal(0, await SecondStartAsync([], home, stderr, _wait));

            Assert.True(app.Main.IsVisible, "the start exited before the running app showed its window");
            Assert.Same(app.Main, lifetime.MainWindow);
            Assert.Equal(1, claim.Requests);
            Assert.Empty(stderr.ToString());
            app.Main.Close();
        });

    [Fact]
    public Task A_second_start_naming_a_vault_selects_it_on_the_unlock_screen_and_unlocks_nothing() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            var other = Path.Combine(home.Path, "other.kdbx");

            using (var vault = ClaimedVault.Create(other, "its password"))
            {
                vault.Save();
            }

            using var stderr = new StringWriter();
            Assert.Equal(0, await SecondStartAsync([other], home, stderr, _wait));

            var main = app.Main!;
            var unlock = Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content);
            Assert.Equal(other, Assert.IsType<UnlockViewModel>(unlock.DataContext).SelectedPath);
            Assert.True(main.IsVisible);
            main.Close();
        });

    [Fact]
    public Task A_second_start_at_login_exits_showing_nothing() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            using var stderr = new StringWriter();
            Assert.Equal(0, Program.Run(["--background"], home.Path, null, NoSecondApp, stderr, _wait));

            WindowInput.Drain();
            Assert.False(app.Main!.IsVisible, "a start at login showed the running app's window");
            Assert.Null(lifetime.MainWindow);
            Assert.Equal(0, claim.Requests);

            // The running app was listening all along: a person's start still reaches it, the first request it hears.
            Assert.Equal(0, await SecondStartAsync([], home, stderr, _wait));
            Assert.True(app.Main.IsVisible);
            Assert.Equal(1, claim.Requests);
            app.Main.Close();
        });

    [Fact]
    public Task A_second_start_by_a_request_exits_showing_nothing_so_two_requests_start_one_app() =>
        HeadlessSession.On(() =>
        {
            using var home = new TempHome();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            using var stderr = new StringWriter();
            Assert.Equal(0, Program.Run([Core.Ownership.InstalledApp.StartFlag, Path.Combine(home.Path, "vault.kdbx")], home.Path, null, NoSecondApp, stderr, _wait));

            WindowInput.Drain();
            Assert.False(app.Main!.IsVisible, "a second start by a request showed the running app's window");
            Assert.Equal(0, claim.Requests);
            Assert.Empty(stderr.ToString());
        });

    [Fact]
    public Task A_start_while_the_running_app_quits_is_not_told_it_was_shown() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            app.Tray!.Menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == AppTray.QuitHeader).Command!.Press();

            using var stderr = new StringWriter();
            Assert.Equal(1, await SecondStartAsync([], home, stderr, _settle));
            Assert.False(app.Main!.IsVisible);
            Assert.Equal(0, claim.Requests);
        });

    [Fact]
    public void A_start_the_holder_never_answers_says_so_and_runs_nothing()
    {
        using var home = new TempHome();
        using var claim = Claim(home);
        using var stderr = new StringWriter();

        Assert.Equal(1, Program.Run([], home.Path, null, NoSecondApp, stderr, TimeSpan.FromMilliseconds(300)));
        Assert.Contains("already running and did not answer", stderr.ToString(), StringComparison.Ordinal);
    }

    /// <summary>A holder that took the start's request but is too busy to answer in time shows its window once it is free, and the start says so rather than that it was not heard.</summary>
    [Fact]
    public void A_start_a_busy_holder_took_says_its_window_shows_once_it_is_free()
    {
        using var home = new TempHome();
        using var claim = Claim(home);
        var busy = new TaskCompletionSource();
        using var listening = claim.Listen(() => busy.Task, _ => { });
        using var stderr = new StringWriter();

        Assert.Equal(1, Program.Run([], home.Path, null, NoSecondApp, stderr, TimeSpan.FromSeconds(2)));
        Assert.Contains("already running and busy; its window shows once it is free", stderr.ToString(), StringComparison.Ordinal);
        busy.SetResult();
    }

    [Fact]
    public async Task A_start_runs_the_app_as_soon_as_the_holder_that_never_answered_quits()
    {
        using var home = new TempHome();
        using var claim = Claim(home);
        AppClaim? taken = null;

        var starting = Task.Run(
            () => Program.Run([], home.Path, null, given => { taken = given; return 7; }, TextWriter.Null, _outwaited),
            Token);
        await Task.Delay(_settle, Token);
        claim.Dispose();

        Assert.True(await Finishes(starting), "the start waited out its time instead of taking the freed home");
        Assert.Equal(7, await starting);
        Assert.NotNull(taken);
    }

    [Fact]
    public async Task A_start_the_runtime_refuses_at_a_squatted_socket_says_so_at_once()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
        {
            Assert.Skip("Windows has no socket file, and root may connect to any");
            return;
        }

        using var home = new TempHome();
        using var claim = Claim(home);
        var path = Path.Combine(Path.GetTempPath(), "CoreFxPipe_") + claim.Endpoint;
        using var squatter = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        try
        {
            squatter.Bind(new UnixDomainSocketEndPoint(path));
            squatter.Listen(1);
            File.SetUnixFileMode(path, UnixFileMode.None);

            using var stderr = new StringWriter();
            var starting = Task.Run(() => Program.Run([], home.Path, null, NoSecondApp, stderr, _outwaited), Token);
            Assert.True(await Finishes(starting), "a refused start waited out its time");
            Assert.Equal(1, await starting);
            Assert.Contains("already running", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // Off the UI thread, which the running app needs to show its window before it answers.
    private static async Task<int> SecondStartAsync(string[] args, TempHome home, TextWriter stderr, TimeSpan wait)
    {
        var starting = Task.Run(() => Program.Run(args, home.Path, null, NoSecondApp, stderr, wait), Token);
        await Until(() => starting.IsCompleted);
        return await starting;
    }

    private static int NoSecondApp(AppClaim _) =>
        throw new InvalidOperationException("a second start ran a second app beside the first");

    private static AppClaim Claim(TempHome home)
    {
        Assert.True(AppClaim.TryAcquire(home.Path, out var claim));
        return claim;
    }

    private static DesktopPreferences Tray(TempHome home)
    {
        var preferences = new DesktopPreferences(home.Path);
        preferences.Update(AppSettings.Default with { StayInTray = true });
        return preferences;
    }

    private static void Attach(ClassicDesktopStyleApplicationLifetime lifetime)
    {
        var subscribe = typeof(ClassicDesktopStyleApplicationLifetime).GetMethod(
            "SubscribeGlobalEvents",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.True(subscribe is not null, "Avalonia no longer has SubscribeGlobalEvents; attach the lifetime another way");
        subscribe.Invoke(lifetime, null);
    }

    private static async Task<bool> Finishes(Task starting) =>
        await Task.WhenAny(starting, Task.Delay(_wait, Token)) == starting;

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + _wait;

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "the app never reached that state");
            WindowInput.Drain();
            await Task.Delay(20, Token);
        }
    }
}
