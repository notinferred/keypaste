using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Waiting to unlock in the app (S-0008a): a request to a locked vault joins its unlock screen's list, the first after a lock brings
/// the window forward asleep, a hidden window comes back at most every 30 seconds, and no agent's or terminal's request makes a
/// password prompt appear or asks Touch ID or Windows Hello (THREATS.md T-7).
/// </summary>
/// <remarks>Each wait is for a positive signal: the request's own reply, the list's rows, or a count the app raised; never a fixed time.</remarks>
[Trait("Level", "UI")]
public sealed class WaitingListTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The home <see cref="App.Launch"/> composes the session from.</summary>
    private static string Home => KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));

    [Fact]
    public Task The_first_request_after_a_lock_brings_the_window_forward_later_ones_join_and_a_hidden_window_comes_back_at_most_every_30_seconds_T81() =>
        WithList(async (list, screen, home, vault, clock, forward, window) =>
        {
            var asked = new List<UnlockWait>();
            list.Joined += (_, request) => asked.Add(request);

            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => asked.Count == 1);
            Assert.Equal([vault], forward);

            window.Showing = true;
            await AskAsync(home, vault, "terminal", "run npm test");
            await Until(() => asked.Count == 2);
            Assert.Single(forward);

            window.Showing = false;
            clock.Advance(WaitingList.ComesBackAtMost - TimeSpan.FromSeconds(1));
            await AskAsync(home, vault, "codex", "a value");
            await Until(() => asked.Count == 3);
            Assert.Single(forward);

            clock.Advance(TimeSpan.FromSeconds(1));
            await AskAsync(home, vault, "cursor", "set github");
            await Until(() => asked.Count == 4);
            Assert.Equal(2, forward.Count);
        });

    [Fact]
    public Task Each_request_is_a_row_on_its_vaults_unlock_screen_counting_down_until_the_vault_opens() =>
        WithList(async (list, screen, home, vault, clock, _, _) =>
        {
            var (token, _) = await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);
            Assert.Equal(("claude-code", "a value", "0:45"), (screen.Waiting[0].Requester, screen.Waiting[0].Asked, screen.Waiting[0].TimeLeft));

            clock.Advance(TimeSpan.FromSeconds(5));
            await Until(() => screen.Waiting[0].TimeLeft == "0:40");

            list.Waiting.Unlocked(vault);
            await Until(() => screen.Waiting.Count == 0);
            Assert.Equal(UnlockWaitState.Unlocked, list.Waiting.StateOf(token!));
        });

    [Fact]
    public Task A_request_left_to_expire_leaves_the_list_and_reads_gone() =>
        WithList(async (list, screen, home, vault, clock, _, _) =>
        {
            var (token, _) = await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);

            clock.Advance(WaitingToUnlock.Expiry);

            await Until(() => screen.Waiting.Count == 0);
            Assert.Equal(UnlockWaitState.Gone, await LockedAppEndpoint.StateAsync(NameOf(home, vault), token!, Token));
        });

    [Fact]
    public Task A_request_for_a_vault_the_app_does_not_list_or_show_is_not_heard() =>
        WithList(async (_, screen, home, vault, _, forward, _) =>
        {
            var elsewhere = Path.Combine(Path.GetDirectoryName(vault)!, "elsewhere.kdbx");

            Assert.Equal((null, string.Empty), await LockedAppEndpoint.WaitAsync(NameOf(home, elsewhere), UnlockWaitKind.Agent, "claude-code", "a value", Token));
            Assert.Empty(forward);
            Assert.Empty(screen.Waiting);
        });

    [Fact]
    public Task A_locked_vaults_form_in_the_list_s_room_lists_its_rows_sleeps_like_the_unlock_screen_and_its_Unlock_wakes_it() =>
        WithList(async (list, _, home, vault, _, _, _) =>
        {
            using var form = new UnlockViewModel(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(), home: home.Path), home.Path, new FakeVaultFilePicker(), () => { });
            Assert.True(form.Offer(vault));
            var woken = new List<UnlockViewModel>();
            list.FormWoken += (_, which) => woken.Add(which);
            list.Follow(form);

            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => form.Waiting.Count == 1);
            list.SleepFormsFor(vault);

            Assert.True(form.IsAsleep, "the form in the list's room stayed awake");
            Assert.False(form.CanTypePassword);
            Assert.False(form.AsksQuickUnlockAtOnce);

            form.WakeCommand.Execute(null);
            Assert.Equal([form], woken);
            Assert.False(form.IsAsleep);
        });

    [Fact]
    public Task An_agents_request_brings_the_locked_app_forward_asleep_asking_nothing_until_Unlock_is_pressed_T7() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var vault = new TempVault();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim, Notifications = new NoSystemNotifications() };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            Assert.True(Screen(app).Offer(vault.Path_));
            Assert.False(app.Main!.IsVisible);

            var (token, refusal) = await LockedAppEndpoint.WaitAsync(NameOf(Home, vault.Path_), UnlockWaitKind.Agent, "claude-code", "a value", Token);
            Assert.True(token is not null, refusal);
            await Until(() => app.Main.IsVisible);

            var screen = Screen(app);
            Assert.True(screen.IsAsleep, "an agent's request left the password field awake");
            Assert.False(screen.CanTypePassword);
            Assert.False(screen.AsksQuickUnlockAtOnce);
            Assert.False(screen.Busy, "an agent's request asked Touch ID or Windows Hello");
            Assert.Equal(vault.Path_, screen.SelectedPath);
            await Until(() => screen.Waiting.Count == 1);

            screen.WakeCommand.Execute(null);
            Assert.False(screen.IsAsleep);
            Assert.True(screen.CanTypePassword);
            app.Main.Close();
        });

    [Fact]
    public Task A_start_by_a_request_that_found_keypaste_closed_opens_at_its_vaults_unlock_without_the_keyboard_its_field_asleep_T7() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var vault = new TempVault();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);

            // Without the tray, where a start at login would show the window as usual; the start names the request's vault, as Program reads it.
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(home.Path), Claim = claim, Notifications = new NoSystemNotifications(), HandedPath = vault.Path_ };
            app.Launch(lifetime, forRequest: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            await Until(() => app.Main!.IsVisible);

            var screen = Screen(app);
            Assert.True(screen.IsAsleep, "a start by a request left the password field awake");
            Assert.False(screen.CanTypePassword);
            Assert.False(screen.Busy, "a start by a request asked Touch ID or Windows Hello");
            Assert.Equal(vault.Path_, screen.SelectedPath);
            Assert.False(app.Main!.IsActive, "a start by a request took the keyboard");
            Assert.Same(app.Main, lifetime.MainWindow);
            app.Main.Close();
        });

    private static Task WithList(Func<WaitingList, UnlockViewModel, TempHome, string, ManualClock, List<string>, ShowingState, Task> test) =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var shown = new TempVault();
            var vault = Path.Combine(shown.Home, "waiting.kdbx");
            File.Copy(shown.Path_, vault);
            var clock = new ManualClock();
            using var vaults = Vaults(clock, home);
            var forward = new List<string>();
            var state = new ShowingState();
            using var list = new WaitingList(vaults, new WaitingToUnlock(clock), clock, _ => { })
            {
                BringForward = forward.Add,
                IsShowing = () => state.Showing,
            };
            using var screen = new UnlockViewModel(vaults.InView.Session, home.Path, new FakeVaultFilePicker(), () => { });
            Assert.True(screen.Offer(vault));
            list.Watch(screen);

            await test(list, screen, home, vault, clock, forward, state);
        });

    private static async Task<(string? Token, string Refusal)> AskAsync(TempHome home, string vault, string requester, string asked)
    {
        var reply = await LockedAppEndpoint.WaitAsync(NameOf(home, vault), UnlockWaitKind.Agent, requester, asked, Token);
        Assert.True(reply.Token is not null, $"{requester}'s request was not held: {reply.Refusal}");
        return reply;
    }

    private static string NameOf(TempHome home, string vault) => NameOf(home.Path, vault);

    private static string NameOf(string home, string vault) => LockedAppEndpoint.NameFor(VaultIdentity.Of(home, vault));

    private static UnlockViewModel Screen(App app) =>
        Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(app.Main!.FindControl<ContentControl>("Root")!.Content).DataContext);

    /// <summary>The open vaults of one locked session on <paramref name="home"/>, which no prompt answers, for a list built without the app.</summary>
    private static OpenVaults Vaults(TimeProvider clock, TempHome home)
    {
        // The open vaults own every session and authority made here.
#pragma warning disable CA2000
        return new OpenVaults(
            new AppVaultSession(CheapKeyDerivation.Policy, clock, home: home.Path),
            () => new AppVaultSession(CheapKeyDerivation.Policy, clock, home: home.Path),
            (vaults, session) => new AppAuthority(session, approverOverride: null, () => new NobodyToAsk(), turns: vaults.Turns, otherKeys: () => vaults.KeysBesides(session), pairings: vaults.Pairings));
#pragma warning restore CA2000
    }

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

    /// <summary>Whether the test says keypaste's window is showing.</summary>
    private sealed class ShowingState
    {
        internal bool Showing { get; set; }
    }
}
