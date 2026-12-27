using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Audit;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Preferences;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.GlobalShortcuts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.ViewModels.Search;
using Keypaste.Desktop.ViewModels.Shell;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Xunit;
using static Keypaste.Desktop.Tests.Session.ClosingTheMainWindowTests;
using static Keypaste.Desktop.Tests.Session.DesktopApprovalTests;

namespace Keypaste.Desktop.Tests.Session;

/// <summary>
/// The search shortcut from another app: the window comes forward with the title bar's search holding the keyboard and its dropdown
/// open on top items; Return copies the chosen password, ⇧⌘C its username and ⌘T its code, by the item pane's own commands and the
/// window's clearing clipboard, and keypaste then hides so the app in use is in front. Escape hands back without a copy; leaving the
/// field or any lock ends it. With every vault locked the unlock screen asks quick unlock at once, and the search follows; a waiting
/// prompt still comes first. What the retired quick search window asserted, moved to the bar (GL-088).
/// </summary>
/// <remarks>The app is composed by <see cref="App.Launch"/> as <see cref="SearchFromAnyAppTests"/> composes it, with a fake clipboard and a hide the test counts.</remarks>
[Trait("Level", "UI")]
public sealed class SearchShortcutHandBackTests
{
    private const string _password = "SENTINEL-QS-PASSWORD-7f3a";
    private const string _notes = "SENTINEL-QS-NOTES-19c2";
    private const string _custom = "SENTINEL-QS-CUSTOM-4b8e";
    private const string _seed = "JBSWY3DPEHPK3PXP";
    private const string _username = "maya@example.com";
    private static readonly EntryName _github = new(string.Empty, "github");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task The_shortcut_and_Search_bring_the_window_forward_on_the_bar_with_top_items_and_Escape_hands_back_without_a_copy() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);

            foreach (var press in new Action[] { running.System.Press, running.App.SearchAtPersonsAct })
            {
                press();
                var bar = await BarAsync(running);

                Assert.True(running.Main.IsVisible);
                Assert.True(bar.HandsBack);
                Assert.IsType<EntriesViewModel>(running.Shell.Content);
                var active = Assert.Single(bar.Suggestions.OfType<SearchSuggestion>(), row => row.IsActive);
                Assert.Equal((SuggestionKind.Item, "github", _username), (active.Kind, active.Text, active.Detail));

                // Handing back, the row's tooltip names the keys that copy: Return the password, ⇧⌘C the username and ⌘T the code.
                var keys = OperatingSystem.IsMacOS() ? ("↩", "⇧⌘C", "⌘T") : ("Enter", "Ctrl Shift C", "Ctrl T");
                Assert.Equal($"Copy password ({keys.Item1}), username ({keys.Item2}) or one-time code ({keys.Item3})", active.KeysHint);

                Key(running.Main, PhysicalKey.Escape);
                Assert.False(bar.HandsBack);
                Assert.Null(running.Clipboard.Content);
            }

            Assert.Equal(2, running.Hidden);
        });

    [Fact]
    public Task A_suggestion_shows_its_title_and_username_and_no_value_reaches_the_screen_or_automation() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);
            running.System.Press();
            var bar = await BarAsync(running);

            WindowInput.Type(running.Main, "git");
            var row = Assert.Single(bar.Suggestions.OfType<SearchSuggestion>(), suggestion => suggestion.Kind == SuggestionKind.Item);
            Assert.Equal(("github", new TextSpan(0, 3), _username), (row.Text, Assert.Single(row.TextMarks), row.Detail));
            Assert.Equal($"github, {_username}", row.ToString());

            foreach (var secret in new[] { _password, _notes, _custom, _seed })
            {
                AutomationSurface.AssertNothingExposes(running.Main, secret);
            }

            // A search never reads a value, so typing one suggests no item.
            bar.Text = string.Empty;
            WindowInput.Type(running.Main, _password);
            Assert.Equal([SuggestionKind.Search], bar.Suggestions.Select(suggestion => suggestion.Kind));
        });

    [Fact]
    public Task Return_copies_the_password_through_the_countdown_hides_keypaste_and_a_lock_clears_it() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);
            running.System.Press();
            var bar = await BarAsync(running);

            WindowInput.Type(running.Main, "git");
            Key(running.Main, PhysicalKey.Enter);
            await Until(() => running.Clipboard.Content is not null);

            Assert.Equal(_password, running.Clipboard.Content);
            Assert.True(running.Clipboard.ContentWasSetAsASecret);
            Assert.True(running.Shell.Clipboard.IsCounting, "the copy started no countdown");
            Assert.Equal("Password", running.Shell.Clipboard.Label);
            Assert.Equal(1, running.Hidden);
            Assert.False(bar.HandsBack);

            await running.App.Vaults!.LockAllAsync(VaultLockReason.Manual);
            await Until(() => running.Clipboard.Content is null);
        });

    /// <summary>The item picked by the arrows goes with its vault's lock, and Return then copies no other in its place, whichever vault the window was built on.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Return_copies_nothing_once_the_picked_items_vault_locked(bool first) =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);
            var vaults = running.App.Vaults!;
            var path = Path.Combine(fixture.Home, "work.kdbx");

            using (var made = ClaimedVault.Create(path, TempVault.Password))
            {
                made.AddEntry(new VaultEntry { Title = "github-work", Username = "work", Password = "SENTINEL-QS-WORK" });
                made.Save();
            }

            using (var master = TempVault.Secret(TempVault.Password))
            {
                Assert.Equal(UnlockOutcome.Opened, vaults.Add(path).Session.TryUnlock(path, master.Value));
            }

            var shell = running.Shell;
            shell.CountWhenAVaultChanged();
            running.System.Press();
            var bar = await BarAsync(running);
            bar.ChooseScopeCommand.Execute(SearchScope.AllVaults);
            WindowInput.Type(running.Main, "github");
            Assert.Equal(2, bar.Suggestions.Count(row => row.Kind == SuggestionKind.Item));
            var picked = first ? "github" : "github-work";

            Pick(picked);
            var open = vaults.Unlocked.Single(vault => ReferenceEquals(vault.Session, shell.Anchor) == first);
            await vaults.LockAloneAsync(open);

            // The first vault's lock builds the window's screen again; the other's only empties what the search holds of it.
            await Until(() => first ? !ReferenceEquals(running.Shell, shell) : bar.Suggestions.All(row => row.Text != picked));
            WindowInput.Drain();
            Assert.Equal(!first, running.Shell.SearchBar.HandsBack);
            Assert.DoesNotContain(running.Shell.SearchBar.Suggestions, row => row.IsActive);

            Key(running.Main, PhysicalKey.Enter);
            Chord(running.Main, PhysicalKey.Enter);
            Chord(running.Main, PhysicalKey.C, RawInputModifiers.Shift);
            Chord(running.Main, PhysicalKey.T);
            WindowInput.Drain();
            Assert.Null(running.Clipboard.Content);
            Assert.Equal(0, running.Hidden);

            if (!first)
            {
                Pick("github");
                Key(running.Main, PhysicalKey.Enter);
                await Until(() => running.Clipboard.Content is not null);
                Assert.Equal(_password, running.Clipboard.Content);
            }

            void Pick(string title)
            {
                for (var tries = 0; tries < 9 && !bar.Suggestions.Any(row => row.IsActive && row.Text == title); tries++)
                {
                    Key(running.Main, PhysicalKey.ArrowDown);
                }

                Assert.Equal(title, bar.Suggestions.Single(row => row.IsActive).Text);
            }
        });

    [Fact]
    public Task Shift_command_C_copies_the_username_plain_and_command_T_the_one_time_code_through_the_countdown() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);

            running.System.Press();
            await BarAsync(running);
            WindowInput.Type(running.Main, "git");
            Chord(running.Main, PhysicalKey.C, RawInputModifiers.Shift);
            await Until(() => running.Hidden == 1);
            Assert.Equal(_username, running.Clipboard.Content);
            Assert.False(running.Clipboard.ContentWasSetAsASecret);
            Assert.False(running.Shell.Clipboard.IsCounting, "a username copied as typed was counted down");

            running.System.Press();
            await BarAsync(running);
            WindowInput.Type(running.Main, "git");
            Chord(running.Main, PhysicalKey.T);
            await Until(() => running.Hidden == 2);
            Assert.Matches("^[0-9]{6}$", running.Clipboard.Content);
            Assert.True(running.Clipboard.ContentWasSetAsASecret);
            Assert.True(running.Shell.Clipboard.IsCounting);
            Assert.Equal("One-time code", running.Shell.Clipboard.Label);
        });

    [Fact]
    public Task Leaving_the_field_or_any_lock_ends_it_without_handing_back() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);

            running.System.Press();
            var bar = await BarAsync(running);
            running.Main.GetVisualDescendants().OfType<ListBoxItem>().First(item => item.IsEffectivelyVisible && item.FindAncestorOfType<ListBox>()?.Name == "Nav").Focus();
            WindowInput.Drain();
            Assert.False(bar.HandsBack);
            Assert.False(bar.IsDropdownOpen);

            running.System.Press();
            await BarAsync(running);
            await running.App.Vaults!.LockAllAsync(VaultLockReason.Manual);
            await Until(() => running.Main.FindControl<ContentControl>("Root")!.Content is UnlockView);
            Assert.Equal(0, running.Hidden);
            Assert.Null(running.Clipboard.Content);
        });

    [Fact]
    public Task A_click_elsewhere_in_the_window_ends_it_without_a_copy_or_handing_back() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);

            running.System.Press();
            var bar = await BarAsync(running);
            var rows = running.Main.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "Rows" && list.IsEffectivelyVisible);
            DrawnFrame.Capture(running.Main);
            var drawn = new Rect(rows.Bounds.Size).TransformToAABB(rows.TransformToVisual(running.Main)!.Value);
            var ground = new Point(drawn.Center.X, drawn.Bottom - 8);
            running.Main.MouseDown(ground, MouseButton.Left);
            running.Main.MouseUp(ground, MouseButton.Left);
            WindowInput.Drain();

            Assert.False(bar.HandsBack, "a click elsewhere left the search handing back");
            Assert.False(bar.IsDropdownOpen);
            Assert.Null(running.Clipboard.Content);
            Assert.Equal(0, running.Hidden);
        });

    [Fact]
    public Task With_every_vault_locked_the_unlock_screen_asks_quick_unlock_at_once_and_the_search_follows_it() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var keys = new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName);
            using var running = await Running.UnlockedAsync(fixture, keys: keys);
            Assert.True(running.App.Authority!.Session.CanResume(running.App.Authority!.Session.VaultPath));
            await running.LockAsync();
            Assert.True(running.UnlockScreen.LeadsWithQuickUnlock);
            running.Main.Close();
            var asked = keys.Asked;

            keys.Response = KeyOutcome.Cancelled;
            running.System.Press();
            await Until(() => keys.Asked == asked + 1 && !running.UnlockScreen.Busy);
            WindowInput.Drain();
            Assert.True(running.Main.IsVisible);
            Assert.IsType<UnlockView>(running.Main.FindControl<ContentControl>("Root")!.Content);

            running.Main.Close();
            keys.Response = KeyOutcome.Released;
            running.System.Press();
            var bar = await BarAsync(running);
            Assert.True(running.App.Authority.Session.IsUnlocked);
            Assert.True(bar.HandsBack);
        });

    /// <summary>macOS answers keypaste coming forward with the message a Dock click sends, which must not open the window over what was asked for.</summary>
    [Fact]
    public Task The_systems_answer_to_coming_forward_leaves_the_search_its_keyboard_and_a_Dock_click_still_opens() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);
            running.System.Press();
            var bar = await BarAsync(running);
            Assert.Equal(1, running.OpenedAgain);

            running.Reopen();
            WindowInput.Type(running.Main, "git");
            Assert.Equal("git", bar.Text);
            Assert.True(bar.HandsBack);

            running.Main.Close();
            running.Reopen();
            Assert.True(running.Main.IsVisible, "a Dock click after the answer did not open the window");
            Assert.Equal(1, running.OpenedAgain);
        });

    [Fact]
    public Task Open_in_the_menu_bar_asks_Touch_ID_once_and_a_Dock_click_later_asks_again() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var keys = new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName);
            var clock = new ManualClock();
            using var running = await Running.UnlockedAsync(fixture, keys: keys, options: new Options { Clock = clock });
            await running.LockAsync();
            running.Main.Close();
            keys.Response = KeyOutcome.Cancelled;
            var asked = keys.Asked;

            running.App.OpenWindowAtPersonsAct();
            await Until(() => keys.Asked == asked + 1 && !running.UnlockScreen.Busy);
            running.Reopen();
            WindowInput.Drain();
            Assert.False(running.UnlockScreen.Busy);
            Assert.Equal(asked + 1, keys.Asked);

            running.Reopen();
            await Until(() => keys.Asked == asked + 2 && !running.UnlockScreen.Busy);

            // An answer that never came is not waited for.
            running.App.OpenWindowAtPersonsAct();
            await Until(() => keys.Asked == asked + 3 && !running.UnlockScreen.Busy);
            clock.Advance(App.ReopenComesWithin);
            running.Reopen();
            await Until(() => keys.Asked == asked + 4 && !running.UnlockScreen.Busy);
        });

    [Fact]
    public Task A_waiting_request_comes_forward_instead_of_the_search() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);
            await using var client = await ConnectAsync(running.App.Authority!, running.Vault);
            var reply = Request(client, running.App, running.Vault);
            var prompt = await PromptAsync(running.Lifetime);

            running.System.Press();
            WindowInput.Drain();

            Assert.False(running.Main.IsVisible, "the search came forward over a waiting request");
            Assert.Equal(1, running.OpenedAgain);
            running.Reopen();
            Assert.False(running.Main.IsVisible, "the system's answer to keypaste coming forward opened the window over the waiting request");
            AssertNothingFocused(prompt, "the prompt came forward with a control focused");
            await Until(() => IsArmed(prompt));
            Click(prompt, "Deny");
            Assert.Equal(AuditDecision.Denied, (await reply.WaitAsync(TimeSpan.FromSeconds(10), Token))!.Decision);
        });

    [Fact]
    public Task Escape_in_the_search_the_shortcut_opened_hides_keypaste_without_a_copy() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture);
            running.System.Press();
            await BarAsync(running);

            Key(running.Main, PhysicalKey.Escape);

            Assert.Equal(1, running.Hidden);
            Assert.False(running.Main.IsVisible);
            Assert.Null(running.Clipboard.Content);
        });

    [Fact]
    public Task Off_a_Mac_a_copy_sends_an_open_window_behind_without_minimizing_or_locking_and_hides_one_that_was_hidden() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            using var running = await Running.UnlockedAsync(fixture, hidden: false, options: new Options(Mac: false));

            // The person is in another app: the window lost activation, and nothing still queued from the unlock gives it back.
            WindowInput.Drain();
            WindowInput.Deactivate(running.Main);
            WindowInput.Drain();
            Assert.False(running.Main.IsActive, "the window was still active, so the press came from keypaste");

            running.System.Press();
            Assert.True((await BarAsync(running)).HandsBack);
            Key(running.Main, PhysicalKey.Enter);
            await Until(() => running.Clipboard.Content is not null);

            Assert.Equal(1, running.SentBehind);
            Assert.True(running.Main.IsVisible);
            Assert.NotEqual(WindowState.Minimized, running.Main.WindowState);
            Assert.True(running.App.Authority!.Session.IsUnlocked, "handing back locked the vault");
            Assert.Equal(_password, running.Clipboard.Content);

            running.Main.Close();
            running.System.Press();
            await BarAsync(running);
            Key(running.Main, PhysicalKey.Escape);
            Assert.False(running.Main.IsVisible);
            Assert.Equal(1, running.SentBehind);
            Assert.True(running.App.Authority.Session.IsUnlocked);
        });

    [Fact]
    public Task A_cancelled_quick_unlock_leaves_no_search_waiting_for_a_later_unlock_nor_one_that_took_too_long() =>
        HeadlessSession.On(async () =>
        {
            using var fixture = new TempVault();
            var keys = new FakeQuickUnlockKeys(MachineQuickUnlock.TouchIdName);
            var clock = new ManualClock(AppClock.Start);
            using var running = await Running.UnlockedAsync(fixture, keys: keys, options: new Options(Clock: clock));
            Assert.True(running.App.Authority!.Session.CanResume(running.App.Authority!.Session.VaultPath));
            await running.LockAsync();
            running.Main.Close();

            keys.Response = KeyOutcome.Cancelled;
            running.System.Press();
            await Until(() => keys.Asked > 0 && !running.UnlockScreen.Busy);
            keys.Response = KeyOutcome.Released;
            await running.UnlockScreen.ResumeAsync();
            await Until(() => running.Main.FindControl<ContentControl>("Root")!.Content is ShellView);
            WindowInput.Drain();
            Assert.False(running.Shell.SearchBar.HandsBack, "an unlock the shortcut did not ask for opened its hand back");
            Assert.False(running.Shell.SearchBar.IsDropdownOpen);

            await running.LockAsync();
            running.Main.Close();
            keys.WhileAsking = () => clock.Advance(TimeSpan.FromMinutes(3));
            running.System.Press();
            await Until(() => running.Main.FindControl<ContentControl>("Root")!.Content is ShellView);
            WindowInput.Drain();
            Assert.False(running.Shell.SearchBar.HandsBack, "a search waited past its two minutes");
        });

    /// <summary>The bar once it holds the keyboard with its dropdown open.</summary>
    private static async Task<SearchBarViewModel> BarAsync(Running running)
    {
        await Until(() => running.Main.FocusManager?.GetFocusedElement() is TextBox { Name: ShellView.SearchName } && running.Shell.SearchBar.IsDropdownOpen);
        return running.Shell.SearchBar;
    }

    /// <summary>A key with this platform's command modifier, as a person presses ⌘ or Ctrl with it.</summary>
    private static void Chord(Window window, PhysicalKey key, RawInputModifiers also = RawInputModifiers.None)
    {
        window.KeyPressQwerty(key, (OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control) | also);
        WindowInput.Drain();
    }

    /// <summary>How a test's app hands back: a Mac's hide, or off a Mac sending its window behind; and what minimizing does.</summary>
    internal sealed record Options(bool Mac = true, TimeProvider? Clock = null);

    /// <summary>The app composed by launch over a vault holding a login with every kind of value, unlocked on its own screen.</summary>
    private sealed class Running : IDisposable
    {
        private Running(TempVault fixture, IQuickUnlockKeys? keys, Options options)
        {
            Vault = Path.Combine(fixture.Home, "agents.kdbx");

            using (var created = ClaimedVault.Create(Vault, TempVault.Password))
            {
                created.AddEntry(new VaultEntry { GroupPath = "env/ci", Title = "DEPLOY_KEY", Password = "SENTINEL-QS-DEPLOY" });
                created.AddEntry(new VaultEntry { Title = "github", Username = _username, Password = _password, Notes = _notes, Url = "https://github.com" });
                Assert.True(created.SetFields(_github, [new FieldWrite("Recovery code", _custom, Protect: true)]));
                Assert.True(created.SetTotp(_github, _seed));
                // A favorite, so the empty search lists it among top items, which no use has made yet.
                Assert.True(created.AddTag(_github, Favorites.Tag));
                TempVault.SeesInTheApp(created, "f21");
                created.Save();
            }

            var preferences = new DesktopPreferences(fixture.Home);
            preferences.Update(settings => settings with { StayInTray = true, CloseAsked = true });

            Lifetime = new ClassicDesktopStyleApplicationLifetime();
            Attach(Lifetime);
            App = new App
            {
                KeyDerivation = CheapKeyDerivation.Policy,
                Preferences = preferences,
                GlobalShortcutFor = () => System,
                Clipboards = _ => Clipboard,
                QuickUnlockKeys = () => keys,
                HideApp = options.Mac ? HideCounted : null,
                SendBehind = options.Mac ? null : _ => SentBehind++,
                Clock = options.Clock ?? TimeProvider.System,
                OpenAgain = _ =>
                {
                    OpenedAgain++;
                    return true;
                },
            };
            App.Launch(Lifetime);
            Lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
            Main = Lifetime.MainWindow!;
        }

        internal string Vault { get; }

        internal ClassicDesktopStyleApplicationLifetime Lifetime { get; }

        internal App App { get; }

        internal Window Main { get; }

        internal FakeGlobalShortcut System { get; } = new();

        internal FakeClipboard Clipboard { get; } = new();

        internal int Hidden { get; private set; }

        /// <summary>How many times keypaste had the system bring it forward.</summary>
        internal int OpenedAgain { get; private set; }

        /// <summary>The message macOS sends for a Dock click, and as its answer to keypaste coming forward.</summary>
        internal void Reopen() => App.OnActivated(null, new ActivatedEventArgs(ActivationKind.Reopen));

        private void HideCounted()
        {
            Hidden++;
            Main.Hide();
        }

        /// <summary>How many times keypaste sent its window behind the app in use, as off a Mac it hands back.</summary>
        internal int SentBehind { get; private set; }

        internal ShellViewModel Shell => Assert.IsType<ShellViewModel>(Assert.IsType<ShellView>(Root).DataContext);

        internal UnlockViewModel UnlockScreen => Assert.IsType<UnlockViewModel>(Assert.IsType<UnlockView>(Root).DataContext);

        private object? Root => Main.FindControl<ContentControl>("Root")!.Content;

        /// <summary>Unlocks on the unlock screen, then closes the window into the tray unless a test keeps it.</summary>
        internal static async Task<Running> UnlockedAsync(TempVault fixture, IQuickUnlockKeys? keys = null, bool hidden = true, Options? options = null)
        {
            var running = new Running(fixture, keys, options ?? new Options());
            running.Main.Show();

            if (keys is not null)
            {
                running.App.Authority!.Session.TurnedOnEarlier(running.Vault);
            }

            await running.UnlockOnScreenAsync();

            if (hidden)
            {
                running.Main.Close();
                Assert.False(running.Main.IsVisible);
            }

            return running;
        }

        /// <summary>Locks every vault and offers this one on the unlock screen again, the window staying where it was.</summary>
        internal async Task LockAsync()
        {
            await App.Vaults!.LockAllAsync(VaultLockReason.Manual);
            await Until(() => Root is UnlockView);
            UnlockScreen.Offer(Vault);
        }

        private async Task UnlockOnScreenAsync()
        {
            Assert.True(UnlockScreen.Offer(Vault));

            foreach (var c in TempVault.Password)
            {
                UnlockScreen.Type(c);
            }

            await UnlockScreen.UnlockAsync();
            await Until(() => Root is ShellView);
        }

        public void Dispose()
        {
            App.Dispose();
            Lifetime.Dispose();
        }
    }
}
