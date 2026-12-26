using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Clipboard;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Clipboard;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Keypaste.Desktop.Views.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// The selected entry's current password: dots until its eye shows it, shown until Hide, leaving the item, the window
/// losing focus or a lock, one value at a time, and a screen that says nothing different while it shows.
/// </summary>
/// <remarks>
/// The pointer and the keys go through the window onto the row the template built, which keeps every binding the
/// pane gives it. The frame it draws is <c>DrawnRevealTests</c>.
/// </remarks>
[Trait("Level", "UI")]
public sealed class CurrentPasswordRevealAutomationTests
{
    private const string _master = "correct horse battery staple";
    private const string _current = "SENTINEL-CURRENT-PASSWORD-5e1d7a";
    private const string _superseded = "SENTINEL-OLD-PASSWORD-4b8e21";
    private const string _neighbour = "SENTINEL-NEIGHBOUR-PASSWORD-80c2f4";

    [Fact]
    public Task Space_on_the_eye_shows_it_and_a_second_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();
        var dots = new string('•', RevealedValue.MaskDots);

        Assert.Equal(dots, screen.Cell.Rendered);

        screen.Click();
        Assert.Equal(_current, screen.Cell.Rendered);
        Assert.Equal(0, screen.Countdown.Landings);

        screen.Click();
        Assert.Equal(dots, screen.Cell.Rendered);
        Assert.Equal(0, screen.Countdown.Landings);
    });

    /// <summary>The pointer resting on the row shows nothing; the eye's click shows it, and it stays once the pointer leaves, until Hide.</summary>
    [Fact]
    public Task The_eye_keeps_it_shown_after_the_pointer_leaves_until_Hide() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();
        screen.Window.Activate();
        Drain();

        WindowInput.Hover(screen.Window, screen.Cell);
        Assert.False(screen.Cell.IsRevealed, "the pointer resting on the row showed the password");

        WindowInput.Tap(screen.Window, screen.Toggle);
        Assert.Equal(_current, screen.Cell.Rendered);
        AutomationSurface.AssertNothingExposes(screen.Window, _current);

        WindowInput.Leave(screen.Window);
        Assert.True(screen.Cell.IsRevealed, "moving the pointer off hid what the eye showed");

        WindowInput.Hover(screen.Window, screen.Toggle);
        WindowInput.Tap(screen.Window, screen.Toggle);
        Assert.False(screen.Cell.IsRevealed);
        Assert.Null(RevealedValue.Shown);
    });

    /// <summary>A window that stops being in front hides what it shows.</summary>
    [Fact]
    public Task The_window_losing_focus_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();
        screen.Window.Activate();
        screen.Click();
        Assert.True(screen.Cell.IsRevealed);

        WindowInput.Deactivate(screen.Window);

        Assert.False(screen.Cell.IsRevealed);
        Assert.Equal(new string('•', RevealedValue.MaskDots), screen.Cell.Rendered);
    });

    /// <summary>The copy icon copies through the clipboard that clears itself and never shows the value.</summary>
    [Fact]
    public Task The_copy_icon_copies_and_leaves_it_masked() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();

        WindowInput.Hover(screen.Window, screen.Cell);
        WindowInput.Tap(screen.Window, screen.Value.CopyButton!);
        Eventually.Holds(() => { Drain(); return screen.Countdown.Landings == 1; }, TimeSpan.FromSeconds(10), "the copy icon copied nothing");
        WindowInput.Leave(screen.Window);

        Assert.False(screen.Cell.IsRevealed);
        Assert.Equal(new string('•', RevealedValue.MaskDots), screen.Cell.Rendered);
        Assert.Equal(_current, screen.Clipboard.Content);
        Assert.True(screen.Clipboard.ContentWasSetAsASecret);
        Assert.True(screen.Countdown.IsCounting);
    });

    /// <summary>The keyboard moving on within the item keeps what the eye showed, so a person can read it while tabbing to Copy.</summary>
    [Fact]
    public Task The_keyboard_moving_within_the_item_keeps_it_shown() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();

        screen.Click();
        Assert.True(screen.Cell.IsRevealed);

        screen.Value.CopyButton!.Focus(Avalonia.Input.NavigationMethod.Tab);
        Drain();

        Assert.True(screen.Cell.IsRevealed);
    });

    /// <summary>
    /// The pane reuses its template for the next entry, so the cell outlives the selection and has
    /// to drop what it was drawing.
    /// </summary>
    [Fact]
    public Task Selecting_another_entry_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();

        screen.Click();
        Assert.Equal(_current, screen.Cell.Rendered);

        screen.Model.Selected = screen.Model.Rows.Single(row => row.Title == "gitlab");
        Drain();

        Assert.Equal(new string('•', RevealedValue.MaskDots), screen.Cell.Rendered);
        AutomationSurface.AssertNothingExposes(screen.Window, _current);
    });

    [Fact]
    public Task Switching_screens_while_shown_takes_the_password_off_the_screen() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();

        screen.Click();
        var cell = screen.Cell;
        Assert.True(cell.IsRevealed);

        screen.Window.Content = null;
        Drain();

        Assert.False(cell.IsRevealed);
    });

    /// <summary>Driven the way the app locks: the session locks and the screen reloads.</summary>
    [Fact]
    public Task Locking_takes_the_password_off_the_screen() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();

        screen.Click();
        var cell = screen.Cell;
        Assert.True(cell.IsRevealed);

        screen.Session.Lock(VaultLockReason.Manual);
        screen.Model.Reload();
        Drain();

        Assert.Null(screen.Model.Detail);
        Assert.False(cell.IsRevealed);
        AutomationSurface.AssertNothingExposes(screen.Window, _current);
    });

    /// <summary>
    /// A click on a locked vault draws nothing.
    /// </summary>
    [Fact]
    public Task A_click_after_the_vault_locked_draws_only_dots() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();

        screen.Session.Lock(VaultLockReason.Manual);
        screen.Click();

        Assert.False(screen.Cell.IsRevealed);
        Assert.Equal(new string('•', RevealedValue.MaskDots), screen.Cell.Rendered);
    });

    /// <summary>
    /// Outside its toggle, the whole window's surface is the same while the characters are drawn, and the
    /// characters really were drawn when the second sweep ran.
    /// </summary>
    [Fact]
    public Task Revealing_changes_nothing_the_accessibility_bus_can_read() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();

        // At rest with focus on the eye, so the only difference Space can make is the reveal.
        ToolTip.SetServiceEnabled(screen.Toggle, false);
        screen.Toggle.Focus();
        Drain();
        var atRest = AutomationSurface.OutsideTheToggles(screen.Window);

        screen.Click();
        var whileShown = AutomationSurface.OutsideTheToggles(screen.Window);

        Assert.Equal(_current, screen.Cell.Rendered);
        Assert.NotEmpty(whileShown);
        Assert.Equal(atRest, whileShown);
        Assert.Contains(whileShown, entry => entry.Text.Contains("github", StringComparison.Ordinal));

        AutomationSurface.AssertNothingExposes(screen.Window, _current);
        AutomationSurface.AssertNothingExposes(screen.Window, _superseded);
    });

    [Fact]
    public Task The_cell_is_named_by_what_it_is_and_contributes_no_peer() => HeadlessSession.On(() =>
    {
        using var screen = new EntryScreen();

        screen.Click();

        Assert.IsType<NoneAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(screen.Cell));
        Assert.Equal("The password", AutomationProperties.GetName(screen.Cell));
    });

    private static void Drain() => Dispatcher.UIThread.RunJobs();

    /// <summary>
    /// The Entries screen with "github" selected: a password replaced once, so it has a history,
    /// beside a neighbour whose password is a different length.
    /// </summary>
    private sealed class EntryScreen : IDisposable
    {
        private readonly string _directory;

        internal EntryScreen()
        {
            _directory = Directory.CreateTempSubdirectory("keypaste-current-reveal-").FullName;
            var path = Path.Combine(_directory, "vault.kdbx");

            using (var vault = ClaimedVault.Create(path, _master))
            {
                vault.AddEntry(new VaultEntry { Title = "github", Username = "me", Password = _superseded });
                vault.UpdateEntry(new VaultEntry { Title = "github", Username = "me", Password = _current });
                vault.AddEntry(new VaultEntry { Title = "gitlab", Username = "me", Password = _neighbour });
                vault.Save();
            }

            Session = new AppVaultSession(CheapKeyDerivation.Policy, new ManualClock(AppClock.Start));

            using (var master = TempVault.Secret(_master))
            {
                Assert.Equal(UnlockOutcome.Opened, Session.TryUnlock(path, master.Value));
            }

            Countdown = new ClipboardCountdown(Clipboard, new ManualClock(AppClock.Start));
            Model = new EntriesViewModel(Session, Countdown);

            // Wide enough for the 32-character value on one line beside its row's three buttons: one that breaks makes its row taller as it shows.
            Window = new Window { Content = new EntriesView { DataContext = Model }, Width = 1200 };
            Window.Show();
            Drain();

            Model.Selected = Model.Rows.Single(row => row.Title == "github");
            Drain();
        }

        internal AppVaultSession Session { get; }

        internal ClipboardCountdown Countdown { get; }

        internal FakeClipboard Clipboard { get; } = new();

        internal EntriesViewModel Model { get; }

        internal Window Window { get; }

        internal RevealedValue Cell =>
            Window.GetVisualDescendants().OfType<RevealedValue>().Single(cell => cell.Name == "CurrentPassword");

        /// <summary>The password's value with its icons.</summary>
        internal CopyableValue Value =>
            Window.GetVisualDescendants().OfType<CopyableValue>().Single(row => row.Name == "CopyPasswordValue");

        /// <summary>The password's eye, whose press shows or hides the value.</summary>
        internal RevealButton Toggle => Value.RevealToggle!;

        /// <summary>Space on the eye, its keyboard's show and hide.</summary>
        internal void Click()
        {
            Toggle.Focus(Avalonia.Input.NavigationMethod.Tab);
            Window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
            Window.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.Space, Avalonia.Input.RawInputModifiers.None);
            Drain();
        }

        public void Dispose()
        {
            Model.Dispose();
            Countdown.Dispose();
            Session.Dispose();
            Window.Close();

            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
