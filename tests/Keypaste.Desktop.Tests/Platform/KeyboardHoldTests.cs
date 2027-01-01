using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Core.Approval;
using Keypaste.Core.Browser;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Prompts;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.Tests.Views.Cards;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;
using Keypaste.Desktop.Views.Vaults;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>A box for a secret shows its caret and line only while what is typed really lands in it, wherever a window is told it is active.</summary>
[Trait("Level", "UI")]
public sealed class KeyboardHoldTests
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    [Fact]
    public Task The_window_a_paired_browser_brings_up_looks_ready_only_once_it_holds_the_keyboard() => WithApp((app, main, keyboard, clock) =>
    {
        WindowInput.Deactivate(main);
        keyboard.Gives = false;
        _ = app.Vaults!.Pairings.ShowAsync(BrowserShow.Unlock, "test", NewLoginPage.None, "Chrome", CancellationToken.None);
        main.Activate();
        WindowInput.Drain();
        clock.Advance(TimeSpan.FromSeconds(3));
        WindowInput.Drain();
        AssertLooksAtRest(Password(main));

        keyboard.Gives = true;
        clock.Advance(KeyboardHold.SlowPoll);
        WindowInput.Drain();
        AssertLooksReady(Password(main));

        WindowInput.Deactivate(main);
        AssertLooksAtRest(Password(main));
        return Task.CompletedTask;
    });

    /// <summary>Opened by the person, the window looks and types as it always did: ready at once, with no clock moved.</summary>
    [Fact]
    public Task A_window_the_person_opens_is_ready_at_once() => WithApp((app, main, _, _) =>
    {
        WindowInput.Deactivate(main);
        app.OpenWindowAtPersonsAct();
        WindowInput.Drain();
        AssertLooksReady(Password(main));
        WindowInput.Type(main, TempVault.Password);
        Assert.Equal(TempVault.Password.Length, ((UnlockViewModel)Screen(main).DataContext!).MaskedLength);
        return Task.CompletedTask;
    });

    /// <summary>A Mac tells the window it is active a moment before the app is, so a key can come before the next look; it is kept, and it shows the box ready.</summary>
    [Fact]
    public Task A_key_that_comes_before_the_next_look_is_kept_and_makes_the_box_ready() => WithApp((app, main, keyboard, _) =>
    {
        WindowInput.Deactivate(main);
        keyboard.Gives = false;
        app.OpenWindowAtPersonsAct();
        WindowInput.Drain();
        AssertLooksAtRest(Password(main));

        keyboard.Gives = true;
        WindowInput.Type(main, TempVault.Password);
        Assert.Equal(TempVault.Password.Length, ((UnlockViewModel)Screen(main).DataContext!).MaskedLength);
        AssertLooksReady(Password(main));
    });

    /// <summary>A card's own box, reached by a press or Tab, follows the same rule, and the card neither takes the keyboard for it nor answers otherwise.</summary>
    [Fact]
    public Task A_value_card_looks_ready_only_once_it_holds_the_keyboard() => HeadlessSession.On(async () =>
    {
        var clock = new ManualClock();
        var keyboard = new FakeWindowKeyboard { Gives = false };
        var screen = new SharedPromptScreen(clock) { Keyboard = keyboard };
        var channel = new WindowApprovalChannel(clock, ApprovalLimits.Default.Window, screen: screen);
        using AgentCardSample on = new();
        var asking = channel.AskAsync(new AgentQuestion(on.AddCron()), TestContext.Current.CancellationToken).AsTask();
        await ClosingTheMainWindowTests.Until(() => screen.Showing?.Window is { IsActive: true });
        var card = Assert.IsType<AgentCardWindow>(screen.Showing!.Window);
        var box = card.FindControl<MaskedInput>("ValueInput")!;

        box.Focus();
        WindowInput.Drain();
        AssertLooksAtRest(box);
        Assert.Equal(0, keyboard.Taken);

        keyboard.Gives = true;
        clock.Advance(KeyboardHold.Poll);
        WindowInput.Drain();
        AssertLooksReady(box);
        Assert.Equal(0, keyboard.Taken);

        card.Close();
        await asking.WaitAsync(_wait, TestContext.Current.CancellationToken);
    });

    /// <summary>The pairing card's name is an ordinary text box, which draws its line and caret itself.</summary>
    [Fact]
    public Task A_cards_text_box_follows_the_same_rule() => HeadlessSession.On(() =>
    {
        var clock = new ManualClock();
        var keyboard = new FakeWindowKeyboard { Gives = false };
        var box = new TextBox { Classes = { "field", "awaits-keyboard" }, Text = "Chrome" };
        var window = new Window { Content = box, Width = 300, Height = 100 };
        _ = new KeyboardHold(window, () => keyboard, clock);
        window.Show();
        window.Activate();
        box.Focus();
        WindowInput.Drain();
        var line = box.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "PART_BorderElement");
        Assert.Equal(box.FindResource(box.ActualThemeVariant, "KpLineUnder"), line.BoxShadow);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(box.CaretBrush).Color);

        keyboard.Gives = true;
        clock.Advance(KeyboardHold.Poll);
        WindowInput.Drain();
        Assert.Equal(box.FindResource(box.ActualThemeVariant, "KpEditLine"), line.BoxShadow);
        Assert.NotEqual(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(box.CaretBrush).Color);
        window.Close();
    });

    /// <summary>
    /// Some window managers never tell a window it is active, so a key that reaches it is the only sign it has the keyboard; the box stays ready
    /// until the window is told it lost it. A Mac's and Windows's own answer is current, so there a key proves nothing, one that comes late included.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_key_shows_a_window_never_told_it_is_active_has_the_keyboard(bool keysProveIt) => HeadlessSession.On(() =>
    {
        var clock = new ManualClock();
        var window = new Window { ShowActivated = false, Width = 300, Height = 100 };
        var hold = new KeyboardHold(window, () => new FakeWindowKeyboard { KeysProveIt = keysProveIt }, clock);
        window.Show();
        WindowInput.Deactivate(window);
        Assert.False(hold.IsHeld);

        WindowInput.Type(window, "k");
        Assert.False(window.IsActive);
        Assert.Equal(keysProveIt, hold.IsHeld);
        clock.Advance(KeyboardHold.Settled);
        Assert.Equal(keysProveIt, hold.Look());

        WindowInput.Deactivate(window);
        Assert.False(hold.IsHeld);
        window.Close();
    });

    /// <summary>Windows can hand over a key queued before the person went to another app, so there a key only has it asked again.</summary>
    [Fact]
    public void Only_on_Linux_is_a_key_proof_by_itself() => Assert.Equal(OperatingSystem.IsLinux(), new SystemWindowKeyboard().KeysProveIt);

    /// <summary>A system that keeps the keyboard elsewhere may do so for as long as the window is up, so it is asked less once the keyboard would have come.</summary>
    [Fact]
    public Task The_looks_slow_down_once_the_keyboard_would_have_come() => HeadlessSession.On(() =>
    {
        var clock = new ManualClock();
        var keyboard = new FakeWindowKeyboard { Gives = false };
        var window = new Window { Width = 300, Height = 100 };
        var hold = new KeyboardHold(window, () => keyboard, clock);
        window.Show();
        window.Activate();
        WindowInput.Drain();
        Assert.Equal(1, LooksIn(KeyboardHold.Poll));

        for (var waited = KeyboardHold.Poll; waited < KeyboardHold.Settled; waited += KeyboardHold.Poll)
        {
            LooksIn(KeyboardHold.Poll);
        }

        Assert.Equal(0, LooksIn(KeyboardHold.SlowPoll - KeyboardHold.Poll));
        Assert.Equal(1, LooksIn(KeyboardHold.Poll));

        keyboard.Gives = true;
        LooksIn(KeyboardHold.SlowPoll);
        Assert.True(hold.IsHeld);

        keyboard.Gives = false;
        WindowInput.Deactivate(window);
        window.Activate();
        WindowInput.Drain();
        Assert.Equal(1, LooksIn(KeyboardHold.Poll));
        window.Close();

        int LooksIn(TimeSpan time)
        {
            var before = keyboard.Looks;
            clock.Advance(time);
            WindowInput.Drain();
            return keyboard.Looks - before;
        }
    });

    /// <summary>New login, which a paired browser brings the window up for, keeps its title's focus but shows no caret and no line to type on until the window holds the keyboard; nothing in it moves.</summary>
    [Fact]
    public Task New_login_looks_ready_only_once_the_window_holds_the_keyboard() => WithApp(async (app, main, keyboard, clock) =>
    {
        WindowInput.Click(main, Password(main));
        WindowInput.Type(main, TempVault.Password);
        Password(main).RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await ClosingTheMainWindowTests.Until(() => main.FindControl<ContentControl>("Root")!.Content is ShellView);
        WindowInput.Deactivate(main);
        keyboard.Gives = false;
        _ = app.Vaults!.Pairings.ShowAsync(BrowserShow.NewLogin, "test", NewLoginPage.Of("https://github.com/login"), "Chrome", CancellationToken.None);
        await ClosingTheMainWindowTests.Until(() => Named<TextBox>(main, "NewItemTitle") is not null);
        main.Activate();
        await ClosingTheMainWindowTests.Until(() => main.IsActive && Named<TextBox>(main, "NewItemTitle") is { IsKeyboardFocusWithin: true });
        DrawnFrame.AssertDrawn(main);

        var title = Named<TextBox>(main, "NewItemTitle")!;
        var titleLine = title.FindAncestorOfType<FieldCell>()!.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Cell");
        var password = Named<MaskedInput>(main, "NewEntryPassword")!;
        var username = Named<UsernameBox>(main, "NewEntryUsername")!.GetVisualDescendants().OfType<TextBox>().First();
        var row = password.FindAncestorOfType<FieldRow>()!;
        var places = (title.Bounds, password.Bounds, row.Bounds);
        Assert.Equal(title.FindResource(title.ActualThemeVariant, "KpLineUnder"), titleLine.BoxShadow);
        AssertCarets(shown: false);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(title.SelectionBrush).Color);

        username.Focus();
        WindowInput.Drain();
        Assert.True(username.IsFocused);
        AssertCarets(shown: false);

        password.Focus();
        WindowInput.Drain();
        Assert.Equal(default, Part("Surface").BoxShadow);
        Assert.True(Part("Rule").IsVisible);

        keyboard.Gives = true;
        clock.Advance(KeyboardHold.Poll);
        WindowInput.Drain();
        DrawnFrame.AssertDrawn(main);
        Assert.Equal(title.FindResource(title.ActualThemeVariant, "KpEditLine"), Part("Surface").BoxShadow);
        Assert.False(Part("Rule").IsVisible);
        AssertCarets(shown: true);
        Assert.Equal(places, (title.Bounds, password.Bounds, row.Bounds));

        Border Part(string name) => row.GetVisualDescendants().OfType<Border>().First(part => part.Name == name);

        void AssertCarets(bool shown) => Assert.All(
            [title.CaretBrush, username.CaretBrush, password.Editor!.CaretBrush],
            brush => Assert.Equal(shown, Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color != Colors.Transparent));
    });

    private static T? Named<T>(Window main, string name)
        where T : Control => main.GetVisualDescendants().OfType<T>().FirstOrDefault(part => part.Name == name);

    private static void AssertLooksAtRest(MaskedInput box)
    {
        Assert.True(box.IsEffectivelyEnabled);
        Assert.Equal(Token(box, "KpLineUnder"), Line(box).BoxShadow);
        Assert.Equal(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(box.Editor!.CaretBrush).Color);
    }

    private static void AssertLooksReady(MaskedInput box)
    {
        Assert.True(box.IsKeyboardFocusWithin);
        Assert.Equal(Token(box, "KpEditLine"), Line(box).BoxShadow);
        Assert.NotEqual(Colors.Transparent, Assert.IsAssignableFrom<ISolidColorBrush>(box.Editor!.CaretBrush).Color);
        Assert.True(box.Editor.HasCaret);
    }

    private static Border Line(MaskedInput box) => box.GetVisualDescendants().OfType<Border>().Single(part => part.Name == "Frame");

    private static object? Token(MaskedInput box, string key) => box.FindResource(box.ActualThemeVariant, key);

    private static UnlockView Screen(Window main) => Assert.IsType<UnlockView>(main.FindControl<ContentControl>("Root")!.Content);

    private static MaskedInput Password(Window main) => Screen(main).GetVisualDescendants().OfType<MaskedInput>().Single(box => box.Name == "Password");

    private static Task WithApp(Action<App, Window, FakeWindowKeyboard, ManualClock> test) => WithApp((app, main, keyboard, clock) =>
    {
        test(app, main, keyboard, clock);
        return Task.CompletedTask;
    });

    private static Task WithApp(Func<App, Window, FakeWindowKeyboard, ManualClock, Task> test) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock();
        var keyboard = new FakeWindowKeyboard();
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        ClosingTheMainWindowTests.Attach(lifetime);
        using var app = new App
        {
            KeyDerivation = CheapKeyDerivation.Policy,
            Preferences = ClosingTheMainWindowTests.Tray(fixture, stays: true),
            QuickUnlockKeys = () => null,
            WindowKeyboard = keyboard,
            Clock = clock,
        };
        app.Launch(lifetime);
        lifetime.ShutdownRequested += (_, e) => e.Cancel = true;
        var main = lifetime.MainWindow!;
        main.Show();
        await ClosingTheMainWindowTests.Until(() => main.FindControl<ContentControl>("Root")!.Content is UnlockView);
        ((UnlockViewModel)Screen(main).DataContext!).TakeHanded(fixture.Path_);
        WindowInput.Drain();
        await test(app, main, keyboard, clock);
    });
}
