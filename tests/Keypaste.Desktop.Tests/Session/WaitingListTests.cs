using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Notifications;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Controls.ButtonStatesTests;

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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ARefreshBetweenOpeningTheVaultAndPublishingItsUnlock_PreservesTheWait(bool refreshFirst) =>
        HeadlessSession.On(async () =>
        {
            using var home = new TempHome();
            using var shown = new TempVault();
            var vault = Path.Combine(shown.Home, "waiting.kdbx");
            File.Copy(shown.Path_, vault);
            var clock = new ManualClock();
            var bridge = new ManualClock();
            using var vaults = Vaults(clock, home);
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vaults.Opened += (_, _) =>
            {
                opened.TrySetResult();
                if (!resume.Task.Wait(_wait))
                {
                    throw new TimeoutException("The unlock notification was not released.");
                }
            };
            var waiting = new WaitingToUnlock(clock);
            var ended = new TaskCompletionSource<UnlockWaitEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
            waiting.Ended += (_, result) => ended.TrySetResult(result.End);
            using var list = new WaitingList(vaults, waiting, clock, _ => { });
            using var screen = new UnlockViewModel(vaults.InView.Session, home.Path, new FakeVaultFilePicker(), () => { });
            Assert.True(screen.Offer(vault));
            list.Watch(screen);

            var name = NameOf(home, vault);
            var asking = UnlockHold.WaitForAgentAsync(name, "editor", "a value", bridge, null, Token);
            await Until(() => bridge.PendingTimers > 0 && waiting.Waiting.Count == 1);
            var unlocking = Task.Run(() => vaults.InView.Session.TryUnlock(vault, TempVault.Password), Token);
            try
            {
                await opened.Task.WaitAsync(_wait, Token);
                Assert.True(vaults.InView.Session.IsUnlocked);
                var owner = ApproverEndpoint.Resolve(null, null, VaultIdentity.Of(home.Path, vault));
                Assert.NotNull(owner);
                await Until(() => ApproverEndpoint.MayListen(owner));
                if (!refreshFirst)
                {
                    resume.TrySetResult();
                    await unlocking.WaitAsync(_wait, Token);
                }

                vaults.Add();
                await Until(() => !ApproverEndpoint.MayListen(name));
                bridge.Advance(UnlockHold.Poll);
                var result = await asking.WaitAsync(_wait, Token);
                Assert.Equal(UnlockHoldOutcome.Unlocked, result.Outcome);
                Assert.Equal(UnlockWaitEnd.Unlocked, await ended.Task.WaitAsync(_wait, Token));
            }
            finally
            {
                resume.TrySetResult();
                await unlocking.WaitAsync(_wait, Token);
            }
        });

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
            Assert.Equal(("claude-code", "a value", "45 s"), (screen.Waiting[0].Requester, screen.Waiting[0].Asked, screen.Waiting[0].TimeLeft));

            clock.Advance(TimeSpan.FromSeconds(5));
            await Until(() => screen.Waiting[0].TimeLeft == "40 s");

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
    public Task A_request_whose_requester_went_before_its_reply_brings_nothing_forward_and_leaves_no_row_T81() =>
        WithList(async (list, waiting, screen, home, vault, _, forward, _) =>
        {
            var joined = new List<UnlockWait>();
            list.Joined += (_, request) => joined.Add(request);
            var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var changes = 0;
            // The app is slow to reply once the request is held, as a busy pool makes it, until the requester has given up and hung up.
            waiting.Changed += (_, _) =>
            {
                Interlocked.Increment(ref changes);

                if (holding.TrySetResult())
                {
                    gone.Task.Wait(_wait);
                }
            };
            using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Token);

            var asking = LockedAppEndpoint.WaitAsync(NameOf(home, vault), UnlockWaitKind.Agent, "claude-code", "a value", giveUp.Token);
            await holding.Task.WaitAsync(_wait, Token);
            await giveUp.CancelAsync();
            Assert.Equal((null, string.Empty), await asking.WaitAsync(_wait, Token));
            gone.SetResult();
            await Until(() => Volatile.Read(ref changes) == 2);
            var drained = false;
            UiThread.Post(() => drained = true);
            await Until(() => drained);

            Assert.Empty(forward);
            Assert.Empty(joined);
            Assert.Empty(screen.Waiting);
        });

    [Theory]
    [InlineData(UnlockWaitEnd.Cancelled)]
    [InlineData(UnlockWaitEnd.Unlocked)]
    [InlineData(UnlockWaitEnd.Locked)]
    [InlineData(UnlockWaitEnd.Expired)]
    public Task A_request_that_ended_before_the_UI_catches_up_brings_nothing_forward(UnlockWaitEnd end) =>
        WithList(async (list, waiting, screen, home, vault, clock, forward, _) =>
        {
            var joined = 0;
            list.Joined += (_, _) => joined++;
            var name = NameOf(home, vault);
            using var done = new ManualResetEventSlim();
            var exchange = Task.Run(async () =>
            {
                try
                {
                    var (token, _, receipts) = await LockedAppEndpoint.WaitAsync(name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
                    Assert.NotNull(token);
                    Assert.NotNull(receipts);
                    // The original listener processes one connection at a time. It must have queued the display before answering this poll.
                    Assert.Equal(UnlockWaitState.Waiting, await LockedAppEndpoint.StateAsync(name, token, Token));
                    switch (end)
                    {
                        case UnlockWaitEnd.Unlocked:
                            waiting.Unlocked(vault);
                            break;
                        case UnlockWaitEnd.Locked:
                            waiting.Lock();
                            break;
                        case UnlockWaitEnd.Expired:
                            clock.Advance(WaitingToUnlock.Expiry);
                            break;
                        default:
                            var cancelled = await LockedAppEndpoint.CancelAgentAsync(name, token, receipts);
                            Assert.False(cancelled.Recorded);
                            break;
                    }

                    Assert.Empty(waiting.Waiting);
                }
                finally
                {
                    done.Set();
                }
            }, Token);

            // Let the UI catch up only after the request has ended.
            Assert.True(done.Wait(_wait, Token));
            await exchange;
            var drained = false;
            UiThread.Post(() => drained = true);
            await Until(() => drained);
            Assert.Empty(screen.Waiting);
            Assert.Empty(forward);
            Assert.Equal(0, joined);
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

            var form = Assert.IsType<UnlockViewModel>(card.DataContext);
            WindowInput.Type(card, "early");
            Assert.Equal(0, form.MaskedLength);

            clock.Advance(TimeSpan.FromSeconds(1));
            await Until(() =>
            {
                WindowInput.Type(card, "s");
                return form.MaskedLength > 0;
            });
            Assert.True(screen.IsAsleep, "the window's own unlock screen woke with the card");
            Assert.Equal(0, screen.MaskedLength);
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
            var warning = Assert.Single(card.GetVisualDescendants().OfType<CaptureWarningView>());
            Assert.False(warning.IsVisible);
            screen.CaptureWarning.Report(true);
            WindowInput.Drain();
            card.UpdateLayout();
            Assert.True(warning.IsEffectivelyVisible);
            Assert.True(warning.Bounds is { Width: > 0, Height: > 0 });
            Assert.Equal(Resources.Strings.CaptureHideFailed, warning.FindControl<ToastBox>("CaptureNotice")!.Message);
            Assert.False(app.Main.IsVisible);
            screen.CaptureWarning.Report(null);
            WindowInput.Drain();
            Assert.False(warning.IsVisible);
            card.Close();
            app.Main!.Close();
        });

    /// <summary>
    /// A browser can start keypaste before any vault was made: the window opens on its own first page, the create form or the databases
    /// KeePassXC last opened where there are any, with no card and nothing asked.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_start_by_a_request_with_no_vault_yet_opens_the_first_page_and_nothing_more_T81(bool keePassXcHasOne) =>
        HeadlessSession.On(() =>
        {
            using var home = new TempHome();
            using var theirs = new TempVault();
            using var claim = Claim(home);
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var ini = Path.Combine(home.Path, "keepassxc.ini");
            File.WriteAllText(ini, $"[General]\nLastOpenedDatabases={theirs.Path_.Replace('\\', '/')}\n");
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = new DesktopPreferences(home.Path), Claim = claim, Notifications = new NoSystemNotifications(), KeePassXcConfigs = () => keePassXcHasOne ? [ini] : [] };
            app.Launch(lifetime, forRequest: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            WindowInput.Drain();

            var screen = Screen(app);
            Assert.NotNull(screen.FirstRun);
            Assert.Equal((!keePassXcHasOne, keePassXcHasOne), (screen.IsCreating, screen.FirstRun.IsChoosing));
            Assert.Null(screen.SelectedPath);
            Assert.False(screen.Busy, "a start by a request asked Touch ID or Windows Hello");
            Assert.True(app.Main!.IsVisible);
            Assert.Equal([app.Main], lifetime.Windows);
            app.Main.Close();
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
            Assert.Equal(UnlockWaitState.Unlocked, app.WaitingList!.StateOf(token!));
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
            var card = new UnlockCardWindow(screen, clock) { Clock = clock };
            card.Show();
            card.Activate();
            await Until(() => card.IsActive);
            WindowInput.Drain();
            var unlock = card.FindControl<Button>("CardUnlock")!;
            Assert.True(unlock.IsEffectivelyVisible);
            Assert.False(unlock.IsEffectivelyEnabled);
            AssertFace(Face(unlock), null, "KpDim");

            clock.Advance(WaitingToUnlock.Expiry);

            await Until(() => card.IsExpired && card.IsArmed);
            Assert.True(card.IsVisible, "the card left without saying its request expired");
            Assert.True(card.FindControl<Control>("ExpiredPanel")!.IsVisible);
            Assert.False(card.FindControl<Control>("Live")!.IsVisible, "an expired card still offered the password field");
            Assert.Equal(UnlockWaitState.Gone, await LockedAppEndpoint.StateAsync(NameOf(home, vault), token!, Token));

            var dismiss = card.FindControl<Button>("CardDismiss")!;
            CardAnswerButtonTests.AssertHover(card, dismiss, "KpFillControl", "ButtonBackgroundPointerOver", "KpText2");
            WindowInput.Tap(card, dismiss);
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
            Assert.Equal("terminal, in a terminal: run npm test", screen.Waiting[0].CardSpoken);

            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 2);

            Assert.Contains("agent", ring.Classes);
            var agent = screen.Waiting.Single(row => row.IsAgent);
            Assert.Equal("claude-code, an agent: a value", agent.CardSpoken);
            card.Close();
        });

    /// <summary>The card's master password stays masked: it has no eye, and nothing is aimed to show what was typed, though its sink could show it.</summary>
    [Fact]
    public Task The_cards_password_has_no_eye_and_reveals_nothing() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);
            screen.Wake();
            var card = new UnlockCardWindow(screen, clock);
            card.Show();
            screen.Type('a');
            WindowInput.Drain();

            var field = card.GetVisualDescendants().OfType<MaskedInput>().Single(input => input.Name == "Password");
            Assert.NotNull(field.Sink?.RevealEntered());
            Assert.False(field.GetVisualDescendants().OfType<RevealButton>().Single().IsVisible, "the card's password has an eye");
            Assert.Null(field.GetVisualDescendants().OfType<RevealedValue>().Single().Source);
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
        WithOneOpenOneLocked(shown: false, async (app, lifetime, acme, acmePath, clock, shell) =>
        {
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
            Assert.Equal(UnlockWaitState.Unlocked, app.WaitingList!.StateOf(token!));
            await Until(() => shell.VaultMenuRows.Any(row => ReferenceEquals(row.Vault.Session, acme.Session) && !row.IsLocked));
        });

    [Fact]
    public Task A_card_and_its_half_typed_password_stay_when_the_app_locks_and_go_as_it_closes() =>
        WithOneOpenOneLocked(shown: false, async (app, lifetime, _, acmePath, clock, _) =>
        {
            var (token, refusal) = await WaitForListeningAsync(NameOf(Home, acmePath));
            Assert.True(token is not null, refusal);
            var card = await CardAsync(lifetime, app);
            var form = Assert.IsType<UnlockViewModel>(card.DataContext);
            clock.Advance(UnlockCardWindow.ArmingDelay);
            await Until(() => app.UnlockCard?.IsArmed == true);
            WindowInput.Type(card, "abc");
            Assert.Equal(3, form.MaskedLength);

            app.Vaults!.LockAll(VaultLockReason.Manual);
            await Until(() => app.Main!.FindControl<ContentControl>("Root")!.Content is UnlockView);
            WindowInput.Drain();
            Assert.True(card.IsVisible, "a lock elsewhere closed the card under someone typing");
            Assert.Equal(3, form.MaskedLength);

            card.Close();
            await Until(() => form.IsDisposed);
            Assert.Equal(0, form.MaskedLength);
            Assert.False(card.IsVisible);
        });

    [Fact]
    public Task With_the_window_open_behind_another_app_a_request_beside_an_open_vault_gets_the_card_and_a_closed_card_comes_back_after_30_seconds() =>
        WithOneOpenOneLocked(shown: true, async (app, lifetime, _, acmePath, clock, _) =>
        {
            Assert.True(app.Main!.IsVisible);
            WindowInput.Deactivate(app.Main);
            Assert.False(app.Main.IsActive);

            var (first, refusal) = await WaitForListeningAsync(NameOf(Home, acmePath));
            Assert.True(first is not null, refusal);
            var card = await CardAsync(lifetime, app);
            card.Close();
            await Until(() => app.UnlockCard is null);

            await AskAsync(Home, acmePath, "codex", "a value");
            await Until(() => app.WaitingList!.WaitsBesidesTheUnlock(acmePath));
            Assert.Null(app.UnlockCard);

            clock.Advance(WaitingList.ComesBackAtMost);
            await AskAsync(Home, acmePath, "cursor", "a value");
            await Until(() => app.UnlockCard is not null);
            app.UnlockCard!.Close();
        });

    [Fact]
    public Task The_card_arms_again_each_time_it_regains_focus_and_holds_its_buttons_and_Return_until_then() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);
            screen.Wake();
            var card = new UnlockCardWindow(screen, clock);
            card.Show();
            card.Activate();
            await Until(() => card.IsActive);

            Assert.False(card.FindControl<Button>("CardUnlock")!.IsEffectivelyEnabled, "Unlock could be pressed in the card's first second");
            Assert.False(card.FindControl<Button>("CardDismiss")!.IsEffectivelyEnabled);
            WindowInput.Enter(card);
            Assert.False(screen.Busy, "Return in the card's first second did something");

            clock.Advance(UnlockCardWindow.ArmingDelay);
            await Until(() => card.IsArmed);
            Assert.True(card.FindControl<Button>("CardUnlock")!.IsEffectivelyEnabled || !screen.UnlockCommand.CanExecute(null));
            WindowInput.Enter(card);
            Assert.False(screen.Busy, "Return on the empty field asked Touch ID or Windows Hello");

            WindowInput.Deactivate(card);
            Assert.False(card.IsArmed, "the card stayed armed after losing focus");
            card.Activate();
            await Until(() => card.IsActive);
            WindowInput.Type(card, "x");
            Assert.Equal(0, screen.MaskedLength);

            clock.Advance(UnlockCardWindow.ArmingDelay);
            await Until(() => card.IsArmed);
            await Until(() =>
            {
                WindowInput.Type(card, "x");
                return screen.MaskedLength > 0;
            });
            card.Close();
        });

    [Fact]
    public Task A_request_for_another_vault_leaves_the_card_on_a_half_typed_password_listing_its_row_and_an_empty_field_moves_to_it() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            // The other vault is the one chosen for agents, which a locked app listens for beside the vault its unlock screen shows.
            var other = Path.Combine(Path.GetDirectoryName(vault)!, "other.kdbx");
            File.Copy(vault, other);
            ChosenVault.Choose(home.Path, other, onlyIfNone: false);
            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);
            screen.Wake();
            var card = new UnlockCardWindow(screen, clock);
            card.Show();
            screen.Type('a');

            var (token, _) = await WaitForListeningAsync(NameOf(home, other));
            Assert.NotNull(token);
            await Until(() => screen.WaitingAnywhere.Count == 2);
            screen.OfferWaiting(other);

            Assert.Equal(Path.GetFullPath(vault), screen.SelectedPath);
            Assert.Equal("other", screen.WaitingAnywhere.Single(row => row.Token == token).Elsewhere);
            Assert.True(card.IsVisible);

            screen.Backspace();
            screen.OfferWaiting(other);
            Assert.Equal(Path.GetFullPath(other), screen.SelectedPath);
            await Until(() => screen.WaitingAnywhere.Single(row => row.Token == token).Elsewhere.Length == 0);
            card.Close();
        });

    [Fact]
    public Task The_same_request_made_again_is_one_sentence_on_the_card() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            for (var i = 1; i <= 2; i++)
            {
                await AskAsync(home, vault, "claude-code", "a value");
                await Until(() => screen.Waiting.Count == i);
            }

            Assert.Single(screen.WaitingAnywhere);
            await AskAsync(home, vault, "claude-code", "run npm test");
            await AskAsync(home, vault, "codex", "a value");
            await Until(() => screen.WaitingAnywhere.Count > 1);
            Assert.Equal(screen.WaitingAnywhere.Select(row => row.CardSentence).Distinct().Count(), screen.WaitingAnywhere.Count);
        });

    [Fact]
    public Task The_card_draws_on_the_surface_token() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.Waiting.Count == 1);
            var card = new UnlockCardWindow(screen, clock) { RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark };
            card.Show();
            var ground = card.FindControl<Border>("Card")!;
            await Until(() => ground.Background is Avalonia.Media.ISolidColorBrush { Color: var dark } && dark == Avalonia.Media.Color.Parse("#0b111c"));
            card.Close();
        });

    /// <summary>
    /// The card says what 114 draws and no more: Unlock and the vault's name, one sentence on who asked, then the password under its line
    /// and Unlock, each across the card, with no timer, no Deny and nothing on what unlocking doesn't answer.
    /// </summary>
    [Fact]
    public Task The_card_holds_its_heading_one_sentence_and_the_way_in() =>
        WithList(async (_, _, screen, home, vault, clock, _, _) =>
        {
            await AskAsync(home, vault, "claude-code", "a value");
            await Until(() => screen.WaitingAnywhere.Count == 1);
            var card = new UnlockCardWindow(screen, clock);
            card.Show();
            WindowInput.Drain();

            string[] words = [.. card.GetVisualDescendants().OfType<TextBlock>()
                .Where(text => text is { IsEffectivelyVisible: true } && !text.Classes.Contains("live") && text.Bounds.Height > 0 && text.TextLayout.TextLines.Sum(line => line.Length) > 0)
                .Select(text => text.Inlines is { Count: > 0 } runs ? string.Concat(runs.OfType<Avalonia.Controls.Documents.Run>().Select(run => run.Text)) : text.Text!)];
            Assert.Equal(["Unlock waiting", screen.WaitingAnywhere[0].CardSentence, Strings.TypeTheVaultPassword, Strings.Unlock], words);

            var body = card.FindControl<StackPanel>("Live")!;
            var password = card.FindControl<Keypaste.Desktop.Controls.MaskedInput>("Password")!;
            var unlock = card.FindControl<Button>("CardUnlock")!;
            Assert.Equal((body.Bounds.Width, body.Bounds.Width), (password.Bounds.Width, unlock.Bounds.Width));
            Assert.Equal(380 - 32 - 2, body.Bounds.Width);
            card.Close();
        });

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

    private static Task<(string? Token, string Refusal)> AskAsync(TempHome home, string vault, string requester, string asked) =>
        AskAsync(home.Path, vault, requester, asked);

    private static async Task<(string? Token, string Refusal)> AskAsync(string home, string vault, string requester, string asked)
    {
        var reply = await LockedAppEndpoint.WaitAsync(NameOf(home, vault), UnlockWaitKind.Agent, requester, asked, Token);
        Assert.True(reply.Token is not null, $"{requester}'s request was not held: {reply.Refusal}");
        return reply;
    }

    private static string NameOf(TempHome home, string vault) => NameOf(home.Path, vault);

    // The app with the test vault open and acme.kdbx beside it, locked; its window shown or kept in the tray.
    private static Task WithOneOpenOneLocked(bool shown, Func<App, ClassicDesktopStyleApplicationLifetime, OpenVault, string, ManualClock, ShellViewModel, Task> test) =>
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
            app.Launch(lifetime, background: !shown);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            if (shown)
            {
                app.Main!.Show();
            }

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

            await test(app, lifetime, acme, acmePath, clock, shell);
            app.Main!.Close();
        });

    private static async Task<ShellViewModel> ShellAsync(App app)
    {
        await Until(() => app.Main!.FindControl<ContentControl>("Root")!.Content is ShellView);
        return Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(app.Main!.FindControl<ContentControl>("Root")!.Content).DataContext);
    }

    // A vault added to the window is listened for once the list hears of it, so the request is sent again, the UI thread free between tries, until it is held.
    private static async Task<(string? Token, string Refusal)> WaitForListeningAsync(string name)
    {
        var deadline = DateTime.UtcNow + _wait;

        while (true)
        {
            WindowInput.Drain();
            var reply = await LockedAppEndpoint.WaitAsync(name, UnlockWaitKind.Agent, "claude-code", "a value", Token);

            if (reply.Token is not null || DateTime.UtcNow >= deadline)
            {
                return reply;
            }

            await Task.Yield();
        }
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
        preferences.Update(settings => settings with { StayInTray = true, CloseAsked = true });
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
