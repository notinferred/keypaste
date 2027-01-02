using System.Reflection;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Approval;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Settings;
using Keypaste.Core.Tests;
using Keypaste.Core.Tests.HardwareKeys;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// Without the tray, closing the main window quits and ends the session even while a request's prompt window is open:
/// the request is refused as locked and the prompt comes down. With the tray the app stays in the menu bar or tray,
/// its vaults unlocked and answering agents, until Lock in the tray or the menus, <c>keypaste lock</c> or quitting. Minimizing into the
/// tray, where chosen, waits while an agent's prompt waits.
/// </summary>
/// <remarks>
/// <para>
/// The app is composed by <see cref="App.Launch"/> into Avalonia's own
/// <see cref="ClassicDesktopStyleApplicationLifetime"/>, whose window tracking decides whether a
/// closed window ends the application. The defect was that lifetime's default: with the prompt
/// still open, the main window was not the last one, so nothing asked the app to quit.
/// </para>
/// <para>
/// <b>Three things differ from a launch</b>, because this assembly shares one dispatcher and a
/// completed shutdown ends it. The lifetime is attached to the running session through its internal
/// <c>SubscribeGlobalEvents</c>, which only <c>StartWithClassicDesktopLifetime</c> calls. The test
/// cancels the shutdown after the app has answered it. And the session is unlocked directly rather
/// than through the unlock screen, so no shell is showing and quitting ends the authority at once;
/// with a shell the app clears the clipboard first and then calls <c>Shutdown</c>, which cannot be
/// cancelled.
/// </para>
/// </remarks>
[Trait("Level", "UI")]
public sealed class ClosingTheMainWindowTests
{
    private const string _sentinel = "SENTINEL-CLOSE-WITH-PROMPT-8c2e47";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static readonly byte[] _keySecret = Convert.FromHexString("3c1d5e7f90a2b4c6d8e0f1325476980badcfe102");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task Closing_the_main_window_with_a_prompt_open_quits_and_refuses_the_request_as_locked() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Vault(fixture);

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: false) };
            app.Launch(lifetime);

            var requested = false;
            lifetime.ShutdownRequested += (_, e) =>
            {
                requested = true;
                e.Cancel = true;
            };

            var main = lifetime.MainWindow!;
            main.Show();

            Unlock(app, vault);
            await using var client = await ConnectAsync(app.Authority!, vault);
            var reply = Request(client, app, vault);
            var prompt = await PromptAsync(lifetime);

            main.Close();

            Assert.True(requested, "closing the main window did not ask the app to quit");
            await AssertRefusedAsLocked(reply);

            await Until(() => !prompt.IsVisible);
            Assert.DoesNotContain(prompt, lifetime.Windows);
            Assert.DoesNotContain(main, lifetime.Windows);
        });

    /// <summary>
    /// The first close asks what closing does: a new person has Keep running chosen, Done keeps the window in the
    /// tray, and the answer is kept, so the next close asks nothing; Escape leaves the window open and asks again at the next close.
    /// </summary>
    [Fact]
    public Task The_first_close_asks_once_with_Keep_running_chosen_and_keeps_the_answer() =>
        HeadlessSession.On(() =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var preferences = new DesktopPreferences(fixture.Home);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences, TrayHostsIcons = true };
            app.Launch(lifetime);
            var requested = false;
            lifetime.ShutdownRequested += (_, e) =>
            {
                requested = true;
                e.Cancel = true;
            };
            var main = (MainWindow)lifetime.MainWindow!;
            main.Show();

            main.Close();
            Assert.True(main.IsVisible, "the first close closed the window without asking");
            Assert.True(main.AsksFirstClose);
            Assert.True(main.FindControl<RadioButton>("KeepRunning")!.IsChecked);
            Assert.Equal(OperatingSystem.IsMacOS() ? Keypaste.Desktop.Resources.Strings.FirstCloseTitleMac : Keypaste.Desktop.Resources.Strings.FirstCloseTitleTray, main.FindControl<TextBlock>("FirstCloseTitle")!.Text);

            // Escape leaves the window as it was and asks nothing yet.
            WindowInput.Escape(main);
            Assert.False(main.AsksFirstClose);
            Assert.True(main.IsVisible);
            Assert.False(preferences.Current.CloseAsked);

            main.Close();
            Assert.True(main.AsksFirstClose);
            main.FindControl<Button>("FirstCloseDone")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(main.IsVisible);
            Assert.False(requested, "Keep running asked the app to quit");
            Assert.True(preferences.Current.CloseAsked);
            Assert.True(preferences.Current.StayInTray);
            Assert.True(app.Tray!.IsShown);

            Item(app, AppTray.OpenHeader).Command!.Press();
            main.Close();
            Assert.False(main.AsksFirstClose);
            Assert.False(main.IsVisible);
        });

    /// <summary>A person who used an earlier version is asked once too, at their next close, with what closing did for them chosen.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task An_earlier_versions_person_is_asked_once_with_their_behaviour_chosen(bool stayed) =>
        HeadlessSession.On(() =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var preferences = new DesktopPreferences(fixture.Home);
            preferences.Update(settings => settings with { StayInTray = stayed, Window = new WindowLayout(40, 40, 1280, 800, WindowMode.Normal, false) });
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences, TrayHostsIcons = true };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            var main = (MainWindow)lifetime.MainWindow!;
            main.Show();

            main.Close();

            Assert.True(main.AsksFirstClose);
            Assert.Equal(stayed, main.FindControl<RadioButton>("KeepRunning")!.IsChecked);
            Assert.Equal(!stayed, main.FindControl<RadioButton>("QuitWhenClosed")!.IsChecked);
            WindowInput.Escape(main);
        });

    /// <summary>Where the desktop shows no tray icon, as Linux without a StatusNotifierWatcher, closing quits and the sheet is not shown.</summary>
    [Fact]
    public Task Without_a_tray_closing_quits_and_asks_nothing() =>
        HeadlessSession.On(() =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var preferences = new DesktopPreferences(fixture.Home);
            preferences.Update(settings => settings with { StayInTray = false });
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences, TrayHostsIcons = false };
            app.Launch(lifetime);
            var requested = false;
            lifetime.ShutdownRequested += (_, e) =>
            {
                requested = true;
                e.Cancel = true;
            };
            var main = (MainWindow)lifetime.MainWindow!;
            main.Show();

            main.Close();

            Assert.False(main.AsksFirstClose);
            Assert.True(requested, "closing without a tray did not quit");
            Assert.False(preferences.Current.CloseAsked);
        });

    [Fact]
    public Task Closing_the_main_window_into_the_tray_keeps_the_vault_unlocked_and_answering_agents_until_Lock() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Vault(fixture);

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true) };
            app.Launch(lifetime);

            var requested = false;
            lifetime.ShutdownRequested += (_, e) =>
            {
                requested = true;
                e.Cancel = true;
            };

            var main = lifetime.MainWindow!;
            main.Show();
            Assert.True(app.Tray!.IsShown);

            Unlock(app, vault);
            await using var client = await ConnectAsync(app.Authority!, vault);

            main.Close();

            Assert.False(requested, "closing into the tray asked the app to quit");
            Assert.False(main.IsVisible);
            Assert.Contains(main, lifetime.Windows);
            Assert.True(app.Authority!.Session.IsUnlocked, "closing the window locked the vault");
            Assert.IsType<AuthorityStatus.Serving>(app.Authority.Status);
            app.Tray.Refresh();
            Assert.True(Item(app, AppTray.LockHeader).IsEnabled, "Lock is off while the vault is open");

            // An agent's request reaches the person while the window is closed, and waits for their answer.
            var reply = Request(client, app, vault);
            var prompt = await PromptAsync(lifetime);
            Assert.True(prompt.IsVisible);
            Assert.False(reply.IsCompleted);
            await Until(() => app.Tray.Icon!.ToolTipText == "keypaste, 1 request waiting");

            Item(app, AppTray.LockHeader).Command!.Press();

            await AssertRefusedAsLocked(reply);
            await Until(() => app.Tray.Icon!.ToolTipText == "keypaste");
            await Until(() => !prompt.IsVisible);
            Assert.False(app.Authority.Session.IsUnlocked);
            await Until(() => main.FindControl<ContentControl>("Root")!.Content is UnlockView);
            await Until(() => { app.Tray.Refresh(); return !Item(app, AppTray.LockHeader).IsEnabled; });

            Item(app, AppTray.OpenHeader).Command!.Press();
            Assert.True(main.IsVisible);
            Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content);

            Item(app, AppTray.QuitHeader).Command!.Press();
            Assert.True(requested, "Quit on the tray menu did not ask the app to quit");
        });

    /// <summary>
    /// The tray hears by itself of a request nobody answered, opened again and expired, and counts it once throughout; a browser's and a
    /// terminal's count too, since each needs the person, and no words there say whose they are.
    /// </summary>
    [Fact]
    public Task The_tray_counts_every_request_that_waits_for_the_person_until_it_ends() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true) };
            app.Launch(lifetime);
            var icon = app.Tray!.Icon!;
            var clock = new ManualClock();
            using var gate = new ApprovalGate(new UnansweredChannel(), clock, app.Vaults!.Turns);
            using var unlock = new SessionLifetime();
            app.Unanswered!.Follow(gate, unlock, "vault", () => null);

            LateAsk.Current = new LateAsk("one", finishes: false, "KEY", "deploy") { AgentWaits = true, Call = Deadline.Starting(clock, ApprovalLimits.Default.Window) };
            using AgentCardSample on = new();
            var asked = gate.AskAsync("KEY|password", new AgentQuestion(on.Migrate()), TestContext.Current.CancellationToken).AsTask();
            LateAsk.Current = null;
            await Until(() => icon.ToolTipText == "keypaste, 1 request waiting");

            clock.Advance(ApprovalLimits.Default.Window);
            await asked;
            await Until(() => app.Unanswered.Aside == 1 && app.Vaults.Turns.Requests == 0);
            Assert.Equal("keypaste, 1 request waiting", icon.ToolTipText);

            var again = app.Unanswered.All.Single().OpenAsync();
            await Until(() => app.Vaults.Turns.Requests == 1);
            Assert.Equal((0, "keypaste, 1 request waiting"), (app.Unanswered.Aside, icon.ToolTipText));
            clock.Advance(ApprovalLimits.Default.Window);
            Assert.False(await again);
            await Until(() => app.Unanswered.Aside == 1);

            clock.Advance(ApprovalLimits.Default.KeptFor);
            await Until(() => icon.ToolTipText == "keypaste");

            Func<CancellationToken, Task>[] others =
            [
                token => gate.AskAsync(ApprovalGate.AskedForMore, () => new TerminalEditPrompt { Command = "keypaste set", Item = "work/github", Changes = ["The password changes."] }, token).AsTask(),
                token => gate.AskAsync(new PairingPrompt { Identity = Core.Browser.BrowserIdentity.ChromeWebStore, Code = "472 913", SuggestedName = "Chrome", TakenNames = [] }, token).AsTask(),
            ];

            foreach (var ask in others)
            {
                using var stop = new CancellationTokenSource();
                var asking = ask(stop.Token);
                await Until(() => icon.ToolTipText == "keypaste, 1 request waiting");
                var said = app.Tray.Menu.Items.OfType<NativeMenuItem>().First().Header!;
                Assert.EndsWith("1 request waiting", said, StringComparison.Ordinal);
                Assert.DoesNotContain("agent", said + icon.ToolTipText, StringComparison.OrdinalIgnoreCase);
                await stop.CancelAsync();
                await asking;
                await Until(() => icon.ToolTipText == "keypaste");
            }

            app.Unanswered.Leave(gate);
        });

    /// <summary>What the person sets for agents' requests is in force for the next request in every open vault, from the start and at each change.</summary>
    [Fact]
    public Task What_is_set_for_agents_requests_is_in_force_from_the_start_and_at_each_change() =>
        HeadlessSession.On(() =>
        {
            using var fixture = new TempVault();
            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var preferences = Tray(fixture, stays: true);
            preferences.Update(settings => settings with { Requests = ApprovalLimits.Default with { MostWaiting = 3 } });
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences };
            app.Launch(lifetime);
            Assert.Equal(3, app.Vaults!.Turns.Limits.MostWaiting);

            preferences.Update(settings => settings with { Requests = settings.Requests with { MostWaiting = 6, Window = TimeSpan.FromSeconds(55) } });

            Assert.Equal((6, TimeSpan.FromSeconds(55)), (app.Vaults.Turns.Limits.MostWaiting, app.Vaults.Turns.Limits.Window));
        });

    // Shows every card and answers none, taking each down when it is withdrawn.
    private sealed class UnansweredChannel : IApprovalChannel
    {
        public async ValueTask<CardAnswer> AskAsync(AgentQuestion question, CancellationToken cancellationToken) => new(await NeverAsync(cancellationToken));

        async ValueTask<ApprovalAnswer> IApprovalChannel.AskAsync(TerminalEditPrompt prompt, CancellationToken cancellationToken) => await NeverAsync(cancellationToken);

        async ValueTask<PairingAnswer> IApprovalChannel.AskAsync(PairingPrompt prompt, CancellationToken cancellationToken)
        {
            await NeverAsync(cancellationToken);
            return PairingAnswer.NoChannel;
        }

        private static async Task<ApprovalAnswer> NeverAsync(CancellationToken cancellationToken)
        {
            var withdrawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = cancellationToken.Register(() => withdrawn.TrySetResult());
            await withdrawn.Task;
            return ApprovalAnswer.TimedOut;
        }
    }

    /// <summary>
    /// Minimizing never hides the window, with a prompt waiting or none, even for someone whose app.toml from an earlier version asked to
    /// minimize into the tray; the tray's Open brings a minimized window back.
    /// </summary>
    [Fact]
    public Task Minimizing_keeps_the_window_whatever_an_earlier_version_kept_and_the_trays_Open_restores_it() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Vault(fixture);
            File.WriteAllText(KeypasteHome.SettingsPath(fixture.Home), "[[settings]]\nstay_in_tray = 1\n\n[[tray]]\nminimize = 1\nclose_asked = 1\n");

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            var preferences = new DesktopPreferences(fixture.Home);
            Assert.True(preferences.StaysInTray);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = preferences };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var main = lifetime.MainWindow!;
            main.Show();

            Unlock(app, vault);
            await using var client = await ConnectAsync(app.Authority!, vault);

            var reply = Request(client, app, vault);
            var prompt = await PromptAsync(lifetime);

            Minimize(main);
            Assert.True(main.IsVisible, "minimizing hid the window while an agent's prompt waited");
            Assert.True(prompt.IsVisible);

            Item(app, AppTray.LockHeader).Command!.Press();
            await AssertRefusedAsLocked(reply);
            await Until(() => !prompt.IsVisible);

            main.WindowState = WindowState.Normal;
            Minimize(main);
            Assert.True(main.IsVisible, "minimizing hid the window");

            Item(app, AppTray.OpenHeader).Command!.Press();
            Assert.True(main.IsVisible);
            Assert.Equal(WindowState.Normal, main.WindowState);
        });

    /// <summary>With the window closed, the menus' Lock (Ctrl/Cmd+L) and <c>keypaste lock</c> still lock the vault, as the tray's Lock does.</summary>
    [Theory]
    [InlineData("the menus' Lock")]
    [InlineData("keypaste lock")]
    public Task A_lock_while_the_window_is_closed_locks_the_vault(string how) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Vault(fixture);

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true) };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var main = lifetime.MainWindow!;
            main.Show();
            Unlock(app, vault);
            await using var client = await ConnectAsync(app.Authority!, vault);

            main.Close();
            Assert.True(app.Authority!.Session.IsUnlocked);

            if (how == "keypaste lock")
            {
                var session = app.Authority.Session.SessionId!;
                Assert.NotNull(await client.LockAsync(new LockRequest { Vault = vault, Session = session }, Token));
            }
            else
            {
                app.Menus!.All.Single(command => command.Header == Keypaste.Desktop.Resources.Strings.LockLabel).Run();
            }

            await Until(() => !app.Authority.Session.IsUnlocked);
            await Until(() => main.FindControl<ContentControl>("Root")!.Content is UnlockView);
            Assert.False(main.IsVisible);
        });

    [Fact]
    public Task Closing_into_the_tray_takes_a_value_being_shown_off_the_screen() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Vault(fixture);

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true) };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var main = lifetime.MainWindow!;
            main.Show();
            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content).DataContext);
            Assert.True(unlock.Offer(vault));

            foreach (var c in TempVault.Password)
            {
                unlock.Type(c);
            }

            await unlock.UnlockAsync();
            await Until(() => main.FindControl<ContentControl>("Root")!.Content is ShellView);
            var shell = Assert.IsType<ShellViewModel>(((ShellView)main.FindControl<ContentControl>("Root")!.Content!).DataContext);
            var entries = Assert.IsType<EntriesViewModel>(shell.Content);
            entries.Selected = entries.Rows.Single(row => row.Title == "DEPLOY_KEY");
            WindowInput.Drain();
            var cell = main.GetVisualDescendants().OfType<RevealedValue>().Single(value => value.Name == "CurrentPassword");
            cell.BeginReveal();
            Assert.Equal(_sentinel, cell.Rendered);

            main.Close();
            WindowInput.Drain();

            Assert.False(main.IsVisible);
            Assert.False(cell.IsRevealed);
            Assert.Null(RevealedValue.Shown);
        });

    [Fact]
    public Task An_unlock_still_under_way_when_the_window_closes_into_the_tray_leaves_the_vault_locked() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var key = new HeldKey(new SoftwareYubiKey(_keySecret));
            var vault = KeyVault(fixture);

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true), HardwareKeys = () => key };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var main = lifetime.MainWindow!;
            main.Show();

            var unlocking = StartUnlock(main, vault);
            await Until(() => key.Asked);

            main.Close();
            key.Answer();
            await Until(() => unlocking.IsCompleted);
            await unlocking;

            Assert.False(app.Authority!.Session.IsUnlocked, "an unlock that finished behind the closed window opened the vault");
            Assert.IsType<AuthorityStatus.Locked>(app.Authority.Status);
            Assert.False(main.IsVisible);
            await Until(() => main.FindControl<ContentControl>("Root")!.Content is UnlockView);
        });

    [Fact]
    public Task A_yubikey_waiting_for_its_touch_stops_waiting_when_the_window_closes_into_the_tray() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var key = new SoftwareYubiKey(_keySecret) { NeverTouched = true };
            var vault = KeyVault(fixture);

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true), HardwareKeys = () => key };
            app.Launch(lifetime);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            var main = lifetime.MainWindow!;
            main.Show();

            var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content).DataContext);
            var unlocking = StartUnlock(main, vault);
            await Until(() => unlock.IsWaitingForTouch);

            main.Close();

            // The key itself would wait thirty seconds; only the close stops it within the wait.
            await Until(() => unlocking.IsCompleted);
            await unlocking;
            Assert.False(app.Authority!.Session.IsUnlocked);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_login_opens_the_locked_window_without_the_keyboard_or_a_vault_claim(bool tray) =>
        HeadlessSession.On(() =>
        {
            using var fixture = new TempVault();
            var vault = Vault(fixture);

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, tray) };
            app.Launch(lifetime, atLogin: true);
            var quitting = false;
            lifetime.ShutdownRequested += (_, e) =>
            {
                quitting = true;
                e.Cancel = true;
            };

            var main = lifetime.MainWindow!;
            Assert.Same(app.Main, main);
            Assert.False(main.ShowActivated);
            main.Show();
            WindowInput.Drain();
            Assert.True(main.IsVisible);
            Assert.False(main.IsActive);
            Assert.True(main.ShowActivated);
            Assert.Equal(tray, app.Tray!.IsShown);
            Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content);
            Assert.False(app.Authority!.Session.IsUnlocked);

            var home = KeypasteHome.Resolve(Environment.GetEnvironmentVariable(KeypasteHome.EnvironmentVariable));
            Assert.True(
                VaultClaim.TryAcquire(home, vault, OwnerKind.CommandLine, out var claim, out var refusal),
                $"a start at login holds the vault: {refusal}");
            claim?.Dispose();

            main.Close();
            Assert.False(main.IsVisible);
            Assert.Equal(!tray, quitting);
            if (tray)
            {
                Assert.True(app.Tray.IsShown);
                Item(app, AppTray.OpenHeader).Command!.Press();
                WindowInput.Drain();
                Assert.True(main.IsVisible);
                Assert.True(main.IsActive);
                main.Close();
            }
        });

    [Fact]
    public Task The_Dock_icon_shows_only_while_the_main_window_is_open_or_a_vault_is_unlocked() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var vault = Vault(fixture);
            var dock = new List<bool>();

            using var lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(lifetime);
            using var app = new App { KeyDerivation = CheapKeyDerivation.Policy, Preferences = Tray(fixture, stays: true), DockIcon = dock.Add };
            app.Launch(lifetime, atLogin: true);
            lifetime.ShutdownRequested += (_, e) => e.Cancel = true;

            lifetime.MainWindow!.Show();
            Assert.True(app.Main!.IsVisible);
            Assert.Equal(new[] { true }, dock);

            app.Main.Close();
            Assert.False(app.Main.IsVisible);
            Assert.Equal(new[] { true, false }, dock);

            // A Dock click while the icon shows reopens through the same Open.
            app.OpenWindow();
            Assert.True(app.Main.IsVisible);
            Assert.Equal(new[] { true, false, true }, dock);

            // With a vault unlocked the icon stays after the window closes, so ⌘Tab and the Dock still reach the app, until it locks.
            Unlock(app, vault);
            app.Main.Close();
            Assert.False(app.Main.IsVisible);
            Assert.Equal(new[] { true, false, true }, dock);

            await app.Vaults!.LockAllAsync(VaultLockReason.Idle);
            await Until(() => dock.Count > 3);
            Assert.Equal(new[] { true, false, true }, dock.Take(3));
            Assert.All(dock.Skip(3), Assert.False);
        });

    /// <summary>A running app whose window the person has closed into the menu bar or tray.</summary>
    internal static void LaunchAndCloseToTray(App app, ClassicDesktopStyleApplicationLifetime lifetime)
    {
        app.Launch(lifetime, atLogin: true);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        var main = lifetime.MainWindow!;
        main.Show();
        main.Close();
        Assert.False(main.IsVisible);
        Assert.True(app.Tray!.IsShown);
    }

    internal static string Vault(TempVault fixture)
    {
        var vault = Path.Combine(fixture.Home, "agents.kdbx");

        using var created = ClaimedVault.Create(vault, TempVault.Password);
        created.AddEntry(new VaultEntry { GroupPath = "env/ci", Title = "DEPLOY_KEY", Password = _sentinel });
        TempVault.SeesInTheApp(created, "f21");
        created.Save();

        return vault;
    }

    private static string KeyVault(TempVault fixture)
    {
        var vault = Path.Combine(fixture.Home, "keyed.kdbx");

        using var key = new HardwareKey(new SoftwareYubiKey(_keySecret), 2);
        using var created = ClaimedVault.CreateWith(vault, TempVault.Password, null, key);
        created.AddEntry(new VaultEntry { GroupPath = "env/ci", Title = "DEPLOY_KEY", Password = _sentinel });
        TempVault.SeesInTheApp(created, "f21");
        created.Save();

        return vault;
    }

    private static Task StartUnlock(Window main, string vault)
    {
        var unlock = Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content).DataContext);
        Assert.True(unlock.Offer(vault));
        unlock.UseHardwareKeyCommand.Press();
        Assert.Equal(2, unlock.HardwareKeySlot);

        foreach (var c in TempVault.Password)
        {
            unlock.Type(c);
        }

        return unlock.UnlockAsync();
    }

    /// <summary>A person who chose, at an earlier close, whether closing keeps keypaste running in the tray.</summary>
    internal static DesktopPreferences Tray(TempVault fixture, bool stays)
    {
        var preferences = new DesktopPreferences(fixture.Home);
        preferences.Update(settings => settings with { StayInTray = stays, CloseAsked = true });
        return preferences;
    }

    private static void Minimize(Window window)
    {
        window.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
    }

    internal static NativeMenuItem Item(App app, string header) =>
        app.Tray!.Menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == header);

    internal static void Unlock(App app, string vault)
    {
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, app.Authority!.Session.TryUnlock(vault, master.Value));
    }

    internal static Task<CredentialReply?> Request(ApproverClient client, App app, string vault) =>
        client.RequestAsync(
            new CredentialRequest
            {
                Entry = "env/ci/DEPLOY_KEY",
                Field = "password",
                Reason = "deploy the billing service",
                Exposure = ["env/**"],
                ClientName = "claude-code",
                ClientLabel = "f21",
                Vault = vault,
                Session = app.Authority!.Session.SessionId!,
            },
            Token).AsTask();

    internal static async Task<Window> PromptAsync(ClassicDesktopStyleApplicationLifetime lifetime)
    {
        await Until(() => lifetime.Windows.Any(window => window is AgentCardWindow));
        return lifetime.Windows.Single(window => window is AgentCardWindow);
    }

    private static async Task AssertRefusedAsLocked(Task<CredentialReply?> reply)
    {
        var answered = await reply.WaitAsync(_wait, Token);

        Assert.NotNull(answered);
        Assert.Equal(AuditDecision.Denied, answered.Decision);
        Assert.Equal(AuditMethod.VaultLocked, answered.Method);
        Assert.Null(answered.Value);
    }

    internal static void Attach(ClassicDesktopStyleApplicationLifetime lifetime)
    {
        var subscribe = typeof(ClassicDesktopStyleApplicationLifetime).GetMethod(
            "SubscribeGlobalEvents",
            BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.True(subscribe is not null, "Avalonia no longer has SubscribeGlobalEvents; attach the lifetime another way");
        subscribe.Invoke(lifetime, null);
    }

    internal static async Task<ApproverClient> ConnectAsync(AppAuthority authority, string vault)
    {
        var endpoint = Assert.IsType<AuthorityStatus.Serving>(authority.Status).Endpoint;
        var client = await ApproverClient.TryConnectAsync(endpoint, _wait, Token);
        Assert.NotNull(client);
        Assert.True((await client.AttachAsync(new AttachRequest(vault) { Client = new AttachClient("claude-code", null, "f21") }, Token))!.Attached);
        return client;
    }

    /// <summary>A key that answers only when the test says, whatever cancels its wait, standing in for an unlock still deriving its key.</summary>
    private sealed class HeldKey(SoftwareYubiKey inner) : IChallengeResponseDevice
    {
        private volatile bool _asked;
        private volatile bool _answered;

        internal bool Asked => _asked;

        internal void Answer() => _answered = true;

        public IReadOnlyList<HardwareKeyInfo> Find() => inner.Find();

        public byte[] Respond(int slot, byte[] challenge, Action touchNeeded, CancellationToken cancellationToken)
        {
            _asked = true;
            Eventually.Holds(() => _answered, _wait, "the test never let the key answer");
            return inner.Respond(slot, challenge, touchNeeded, CancellationToken.None);
        }
    }

    internal static Task Until(Func<bool> condition) =>
        Eventually.HoldsAsync(() => { WindowInput.Drain(); return condition(); }, _wait, "the app never reached that state");
}
