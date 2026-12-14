using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Waiting to unlock in the app: a request to a locked vault joins its unlock screen's list, the first after a lock puts up the unlock
/// card, which takes keys only a second after it takes focus, a hidden window comes back at most every 30 seconds, and no agent's or
/// terminal's request asks Touch ID or Windows Hello (THREATS.md T-7).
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
        WithList(async (list, _, screen, home, vault, clock, forward, window) =>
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
        WithList(async (_, waiting, screen, home, vault, clock, _, _) =>
        {
            var (token, _) = await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);
            Assert.Equal(("claude-code", "a value", "0:45"), (screen.Waiting[0].Requester, screen.Waiting[0].Asked, screen.Waiting[0].TimeLeft));

            clock.Advance(TimeSpan.FromSeconds(5));
            await Until(() => screen.Waiting[0].TimeLeft == "0:40");

            waiting.Unlocked(vault);
            await Until(() => screen.Waiting.Count == 0);
            Assert.Equal(UnlockWaitState.Unlocked, waiting.StateOf(token!));
        });

    [Fact]
    public Task A_request_left_to_expire_leaves_the_list_and_reads_gone() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            var (token, _) = await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);

            clock.Advance(WaitingToUnlock.Expiry);

            await Until(() => screen.Waiting.Count == 0);
            Assert.Equal(UnlockWaitState.Gone, await LockedAppEndpoint.StateAsync(NameOf(home, vault), token!, Token));
        });

    [Fact]
    public Task A_request_for_a_vault_the_app_does_not_list_or_show_is_not_heard() =>
        WithList(async (_, _, screen, home, vault, _, forward, _) =>
        {
            var elsewhere = Path.Combine(Path.GetDirectoryName(vault)!, "elsewhere.kdbx");

            Assert.Equal((null, string.Empty), await LockedAppEndpoint.WaitAsync(NameOf(home, elsewhere), UnlockWaitKind.Agent, "claude-code", "a value", Token));
            Assert.Empty(forward);
            Assert.Empty(screen.Waiting);
        });

    [Fact]
    public Task A_locked_vaults_form_in_the_list_s_room_lists_its_rows_sleeps_like_the_unlock_screen_and_its_Unlock_wakes_it() =>
        WithList(async (list, _, _, home, vault, _, _, _) =>
        {
            using var form = new UnlockViewModel(new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(), home: home.Path), home.Path, new FakeVaultFilePicker(), () => { });
            Assert.True(form.Offer(vault));
            var woken = new List<IUnlockForm>();
            list.FormWoken += (_, which) => woken.Add(which);
            list.Follow(form);

            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => form.Waiting.Count == 1);
            list.SleepFormsFor(vault);

            Assert.True(form.IsAsleep, "the form in the list's room stayed awake");
            Assert.False(form.CanTypePassword);
            Assert.False(form.AsksQuickUnlockAtOnce);

            form.WakeCommand.Execute(null);
            Assert.Same(form, Assert.Single(woken));
            Assert.False(form.IsAsleep);
        });

    [Fact]
    public Task An_agents_request_to_the_locked_app_puts_up_a_card_whose_password_field_takes_keys_after_a_second_while_the_window_stays_hidden_T7() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var vault = new TempVault();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var clock = new ManualClock();
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim, Notifications = new NoSystemNotifications(), Clock = clock };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            Assert.True(Screen(app).Offer(vault.Path_));
            Assert.False(app.Main!.IsVisible);

            var (token, refusal) = await LockedAppEndpoint.WaitAsync(NameOf(Home, vault.Path_), UnlockWaitKind.Agent, "claude-code", "a value", Token);
            Assert.True(token is not null, refusal);
            var card = await CardAsync(lifetime, app);

            var screen = Screen(app);
            Assert.False(app.Main.IsVisible, "an agent's request brought keypaste's window forward");
            Assert.False(screen.Busy, "an agent's request asked Touch ID or Windows Hello");
            Assert.Equal(vault.Path_, screen.SelectedPath);
            await Until(() => screen.Waiting.Count == 1);

            WindowInput.Type(card, "early");
            Assert.Equal(0, screen.MaskedLength);

            clock.Advance(TimeSpan.FromSeconds(1));
            await Until(() =>
            {
                WindowInput.Type(card, "s");
                return screen.MaskedLength > 0;
            });
            card.Close();
            app.Main!.Close();
        });

    [Fact]
    public Task A_start_by_a_request_that_found_keypaste_closed_puts_up_the_card_at_its_vaults_unlock_and_leaves_the_window_hidden_T7() =>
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

            var card = await CardAsync(lifetime, app);

            var screen = Screen(app);
            Assert.False(screen.Busy, "a start by a request asked Touch ID or Windows Hello");
            Assert.Equal(vault.Path_, screen.SelectedPath);
            Assert.False(app.Main!.IsVisible, "a start by a request showed keypaste's window");
            Assert.Same(app.Main, lifetime.MainWindow);
            card.Close();
            app.Main!.Close();
        });

    [Fact]
    public Task The_master_password_typed_in_the_card_unlocks_the_vault_lets_the_request_go_on_and_closes_the_card() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var vault = new TempVault();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var clock = new ManualClock();
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim, Notifications = new NoSystemNotifications(), Clock = clock };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            Assert.True(Screen(app).Offer(vault.Path_));

            var (token, refusal) = await LockedAppEndpoint.WaitAsync(NameOf(Home, vault.Path_), UnlockWaitKind.Agent, "claude-code", "a value", Token);
            Assert.True(token is not null, refusal);
            var card = await CardAsync(lifetime, app);
            clock.Advance(TimeSpan.FromSeconds(1));
            await Until(() => app.UnlockCard?.IsArmed == true);

            WindowInput.Type(card, TempVault.Password);
            WindowInput.Enter(card);

            await Until(() => app.Main!.FindControl<ContentControl>("Root")!.Content is ShellView);
            Assert.False(card.IsVisible, "the card stayed up after its vault opened");
            Assert.Null(app.UnlockCard);
            Assert.False(app.Main!.IsVisible, "unlocking in the card brought keypaste's window forward");
            app.Main!.Close();
        });

    [Fact]
    public Task Once_its_last_request_expires_the_card_says_nothing_was_given_until_Dismiss_and_the_request_reads_gone() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            var (token, _) = await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);
            screen.Wake();
            var card = new UnlockCardWindow(screen, clock);
            card.Show();

            clock.Advance(WaitingToUnlock.Expiry);

            await Until(() => card.IsExpired);
            Assert.True(card.IsVisible, "the card left without saying its request expired");
            Assert.True(card.FindControl<Control>("ExpiredPanel")!.IsVisible);
            Assert.False(card.FindControl<Control>("Live")!.IsVisible, "an expired card still offered the password field");
            Assert.Equal(UnlockWaitState.Gone, await LockedAppEndpoint.StateAsync(NameOf(home, vault), token!, Token));

            card.FindControl<Button>("CardDismiss")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Until(() => !card.IsVisible);
        });

    [Fact]
    public Task An_agents_request_gives_the_card_the_agent_ring_and_mark_and_a_terminals_keeps_the_plain_ring() =>
        WithList(async (_, _, screen, home, vault, _, _, _) =>
        {
            var (terminal, refusal) = await LockedAppEndpoint.WaitAsync(NameOf(home, vault), UnlockWaitKind.Terminal, "terminal", "run npm test", Token);
            Assert.True(terminal is not null, refusal);
            await Until(() => screen.Waiting.Count == 1);
            screen.Wake();
            var card = new UnlockCardWindow(screen, new ManualClock());
            card.Show();
            var ring = card.FindControl<Border>("Card")!;

            Assert.DoesNotContain("agent", ring.Classes);
            Assert.True(screen.Waiting[0].IsTerminal);
            Assert.StartsWith("terminal, in a terminal: run npm test", screen.Waiting[0].CardSpoken, StringComparison.Ordinal);

            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 2);

            Assert.Contains("agent", ring.Classes);
            var agent = screen.Waiting.Single(row => row.IsAgent);
            Assert.StartsWith("claude-code, an agent: a value", agent.CardSpoken, StringComparison.Ordinal);
            card.Close();
        });

    [Fact]
    public Task Escape_closes_the_card_only_once_it_has_armed() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);
            screen.Wake();
            var card = new UnlockCardWindow(screen, clock);
            card.Show();
            card.Activate();

            WindowInput.Escape(card);
            Assert.True(card.IsVisible, "Escape in the card's first second closed it");

            clock.Advance(UnlockCardWindow.ArmingDelay);
            await Until(() => card.IsArmed);

            // The press alone: the card is gone before its key comes up.
            card.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            await Until(() => !card.IsVisible);
        });

    [Fact]
    public Task A_request_to_a_vault_locked_beside_an_open_one_puts_up_the_card_and_the_shell_lists_the_vault_open_after_it_unlocks_there() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var vault = new TempVault();
            var acmePath = Path.Combine(vault.Home, "acme.kdbx");
            File.Copy(vault.Path_, acmePath);
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var clock = new ManualClock();
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim, Notifications = new NoSystemNotifications(), Clock = clock };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var unlock = Screen(app);
            Assert.True(unlock.Offer(vault.Path_));

            foreach (var c in TempVault.Password)
            {
                unlock.Type(c);
            }

            await unlock.UnlockAsync();
            var shell = await ShellAsync(app);
            var acme = app.Vaults!.Add(acmePath);
            Assert.False(acme.Session.IsUnlocked);

            var (token, refusal) = await WaitForListeningAsync(NameOf(Home, acmePath));
            Assert.True(token is not null, refusal);
            var card = await CardAsync(lifetime, app);
            Assert.False(app.Main!.IsVisible, "a request to a vault locked beside an open one brought the window forward");

            clock.Advance(UnlockCardWindow.ArmingDelay);
            await Until(() => app.UnlockCard?.IsArmed == true);
            WindowInput.Type(card, TempVault.Password);
            WindowInput.Enter(card);

            await Until(() => acme.Session.IsUnlocked && app.UnlockCard is null);
            Assert.False(card.IsVisible);
            await Until(() => shell.SidebarRows.OfType<VaultRow>().Any(row => ReferenceEquals(row.Vault.Session, acme.Session) && !row.IsLocked));
            app.Main.Close();
        });

    [Fact]
    public Task For_a_vault_that_needs_a_YubiKey_the_card_offers_Open_keypaste_which_opens_the_window_at_its_unlock_awake() =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var vault = new TempVault();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var clock = new ManualClock();
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(home), Claim = claim, Notifications = new NoSystemNotifications(), Clock = clock };
            app.Launch(lifetime, background: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            var screen = Screen(app);
            Assert.True(screen.Offer(vault.Path_));

            var (token, refusal) = await LockedAppEndpoint.WaitAsync(NameOf(Home, vault.Path_), UnlockWaitKind.Agent, "claude-code", "a value", Token);
            Assert.True(token is not null, refusal);
            var card = await CardAsync(lifetime, app);
            var open = card.FindControl<Button>("CardOpenKeypaste")!;
            Assert.False(open.IsVisible, "the card offered the window for a vault its password alone opens");

            Assert.True(screen.Offer(vault.Path_, keyfile: null, hardwareKeySlot: 2));
            await Until(() => open.IsVisible);

            open.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

            await Until(() => app.Main!.IsVisible && app.UnlockCard is null);
            Assert.False(card.IsVisible);
            Assert.False(screen.IsAsleep, "Open keypaste left the window's unlock asleep");
            app.Main!.Close();
        });

    [Theory]
    [InlineData(false, 1.0, 1608, 0)]
    [InlineData(true, 1.0, 1608, 796)]
    [InlineData(true, 2.0, 1296, 512)]
    public void The_card_sits_8_px_in_from_the_icons_corner_under_the_menu_bar_or_above_the_tray(bool windows, double scaling, int x, int y)
    {
        // A 1920 × 1080 working area from the top left, and a window of 328 × 300 at scale 1, its 24 px shadow band included.
        var size = new Avalonia.PixelSize((int)(328 * scaling), (int)(300 * scaling));

        var at = UnlockCardWindow.PositionIn(new Avalonia.PixelRect(0, 0, 1920, 1080), size, scaling, UnlockCardWindow.CornerFor(windows));

        Assert.Equal(new Avalonia.PixelPoint(x, y), at);
    }

    private static Task WithList(Func<WaitingList, WaitingToUnlock, UnlockViewModel, TempHome, string, ManualClock, List<string>, ShowingState, Task> test) =>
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
            var waiting = new WaitingToUnlock(clock);
            using var list = new WaitingList(vaults, waiting, clock, _ => { })
            {
                BringForward = forward.Add,
                IsShowing = () => state.Showing,
            };
            using var screen = new UnlockViewModel(vaults.InView.Session, home.Path, new FakeVaultFilePicker(), () => { });
            Assert.True(screen.Offer(vault));
            list.Watch(screen);

            await test(list, waiting, screen, home, vault, clock, forward, state);
        });

    private static async Task<(string? Token, string Refusal)> AskAsync(TempHome home, string vault, string requester, string asked)
    {
        var reply = await LockedAppEndpoint.WaitAsync(NameOf(home, vault), UnlockWaitKind.Agent, requester, asked, Token);
        Assert.True(reply.Token is not null, $"{requester}'s request was not held: {reply.Refusal}");
        return reply;
    }

    private static string NameOf(TempHome home, string vault) => NameOf(home.Path, vault);

    private static async Task<ShellViewModel> ShellAsync(App app)
    {
        await Until(() => app.Main!.FindControl<ContentControl>("Root")!.Content is ShellView);
        return Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(app.Main!.FindControl<ContentControl>("Root")!.Content).DataContext);
    }

    // A vault added to the window is listened for once the list hears of it, so the request is sent again until it is held.
    private static async Task<(string? Token, string Refusal)> WaitForListeningAsync(string name)
    {
        (string? Token, string Refusal) reply = (null, string.Empty);
        await Until(() =>
        {
            reply = LockedAppEndpoint.WaitAsync(name, UnlockWaitKind.Agent, "claude-code", "a value", Token).GetAwaiter().GetResult();
            return reply.Token is not null;
        });
        return reply;
    }

    // The card is any window but keypaste's own that comes up and takes the keyboard.
    private static async Task<Window> CardAsync(ClassicDesktopStyleApplicationLifetime lifetime, App app)
    {
        await Until(() => lifetime.Windows.Any(window => !ReferenceEquals(window, app.Main) && window.IsVisible && window.IsActive));
        return lifetime.Windows.First(window => !ReferenceEquals(window, app.Main) && window.IsVisible && window.IsActive);
    }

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

    private static Task Until(Func<bool> condition) =>
        Eventually.HoldsAsync(() => { WindowInput.Drain(); return condition(); }, _wait, "the app never reached that state");

    /// <summary>Whether the test says keypaste's window is showing.</summary>
    private sealed class ShowingState
    {
        internal bool Showing { get; set; }
    }
}
