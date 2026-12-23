using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Resources;
using Keypaste.Desktop.Session;
using Keypaste.Desktop.Tests.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Tests.Session;
using Keypaste.Desktop.ViewModels.Vaults;
using Keypaste.Desktop.Views.Cards;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Cards;

[Trait("Level", "UI")]
public sealed class UnlockCardTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task The_password_keeps_its_label_and_mask_before_and_after_typing(bool quick) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home, quickUnlock: new FakeQuickUnlockKeys { Available = quick });
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        Assert.Equal(quick, session.KeepsQuickUnlock);
        session.Lock(VaultLockReason.Manual);
        using var model = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        var card = new UnlockCardWindow(model, clock);
        card.Show();
        card.Activate();
        DrawnFrame.AssertDrawn(card);

        var password = card.FindControl<MaskedInput>("Password")!;
        var label = card.FindControl<TextBlock>("CardPasswordPrompt")!;
        var prompt = quick ? Strings.OrTypeTheVaultPassword : Strings.TypeTheVaultPassword;
        Assert.Equal(quick, card.FindControl<Button>("CardQuickUnlock")!.IsEffectivelyVisible);
        // 114: Touch ID or Windows Hello across the card, the password across it 8 under.
        var body = card.FindControl<StackPanel>("Live")!;
        Assert.Equal(body.Bounds.Width, password.Bounds.Width);
        if (quick)
        {
            var touch = card.FindControl<Button>("CardQuickUnlock")!;
            Assert.Equal(body.Bounds.Width, touch.Bounds.Width);
            Assert.Equal(8, label.TranslatePoint(default, body)!.Value.Y - touch.Bounds.Bottom);
            Assert.False(card.FindControl<Button>("CardUnlock")!.IsEffectivelyVisible);
        }

        Assert.Null(card.FocusManager!.GetFocusedElement());
        Assert.Equal(prompt, label.Text);
        Assert.Equal(11.5, label.FontSize);
        Assert.Equal(16, label.LineHeight);
        Assert.Equal(Application.Current!.FindResource(card.ActualThemeVariant, "KpDim"), label.Foreground);
        Assert.Null(password.PlaceholderText);
        Assert.Equal(4, password.Bounds.Top - label.Bounds.Bottom);
        Assert.Empty(LabelledFields.Problems(card));
        AssertPasswordNames(password, label);

        Assert.False(card.IsArmed);
        card.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        card.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.Null(card.FocusManager!.GetFocusedElement());
        WindowInput.Type(card, "pending");
        Assert.Equal(0, password.MaskedLength);
        clock.Advance(UnlockCardWindow.ArmingDelay);
        WindowInput.Drain();
        AssertReady(card);
        const string sample = "demo-card-value";
        WindowInput.Type(card, sample);
        Assert.Equal(sample.Length, password.MaskedLength);
        Assert.True(password.Editor!.AlwaysMasked);
        Assert.False(password.Eye!.IsEffectivelyVisible);
        Assert.True(label.IsEffectivelyVisible);
        Assert.Equal(prompt, label.Text);
        AssertPasswordNames(password, label);
        Assert.Empty(password.GetVisualDescendants().OfType<TextBox>());
        AutomationSurface.AssertNothingExposes(password, sample);
        card.Close();
    });

    /// <summary>In its first second the box takes no key and looks so: nothing in the card has the focus, whose line and caret say "type here".</summary>
    [Fact]
    public Task The_box_looks_ready_only_once_it_takes_keys() => WithCard((card, _, clock) =>
    {
        AssertNotReady(card);

        clock.Advance(UnlockCardWindow.ArmingDelay);
        WindowInput.Drain();

        AssertReady(card);
        WindowInput.Deactivate(card);
        AssertNotReady(card);
    });

    /// <summary>Typing already under way, or begun before the box is ready, is left out whole: no end of it makes a wrong password.</summary>
    [Fact]
    public Task Typing_that_runs_past_the_first_second_leaves_nothing_in_the_box() => WithCard((card, form, clock) =>
    {
        foreach (var key in TempVault.Password)
        {
            WindowInput.Type(card, key.ToString());
            clock.Advance(TimeSpan.FromMilliseconds(170));
            WindowInput.Drain();
            Assert.Equal(0, form.MaskedLength);
            AssertNotReady(card);
        }

        WindowInput.Enter(card);
        Assert.False(form.Busy, "Return at the end of it tried to unlock");

        clock.Advance(UnlockCardWindow.ArmingDelay);
        WindowInput.Drain();
        AssertReady(card);
        WindowInput.Type(card, TempVault.Password);
        Assert.Equal(TempVault.Password.Length, form.MaskedLength);
    });

    /// <summary>A system that keeps the keyboard in the app in use can still tell the card it is active; the box is not ready until the keyboard is really there.</summary>
    [Fact]
    public Task A_card_the_system_gives_no_keyboard_never_looks_ready_until_it_does()
    {
        var keyboard = new FakeCardKeyboard { Gives = false };
        return WithCard((card, form, clock) =>
        {
            Assert.True(card.IsActive);
            clock.Advance(UnlockCardWindow.ArmingDelay * 3);
            WindowInput.Drain();
            AssertNotReady(card);

            keyboard.Gives = true;
            clock.Advance(UnlockCardWindow.ArmingDelay);
            WindowInput.Drain();
            AssertReady(card);

            // Taken away with no word to the window, before the second is over.
            WindowInput.Deactivate(card);
            card.Activate();
            WindowInput.Drain();
            keyboard.Gives = false;
            clock.Advance(UnlockCardWindow.ArmingDelay);
            WindowInput.Drain();
            AssertNotReady(card);
            Assert.Equal(0, form.MaskedLength);
        }, keyboard);
    }

    /// <summary>However the card closes, the keyboard goes back to the app the person was in last, or stays where they moved.</summary>
    [Theory]
    [InlineData(false, false, 7)]
    [InlineData(true, false, 9)]
    [InlineData(true, true, 0)]
    public Task Closing_gives_the_keyboard_back_to_the_app_last_in_use(bool movedAway, bool stayedThere, int given)
    {
        var keyboard = new FakeCardKeyboard { App = 7 };
        return WithCard((card, _, _) =>
        {
            if (movedAway)
            {
                keyboard.App = 9;
                WindowInput.Deactivate(card);

                if (!stayedThere)
                {
                    card.Activate();
                    WindowInput.Drain();
                }
            }

            card.Close();
            Assert.Equal(given, keyboard.GivenTo);
        }, keyboard);
    }

    /// <summary>A card taking another's place, as a second locked vault's does, takes the keyboard from it and goes back to the same app.</summary>
    [Fact]
    public Task A_card_that_takes_anothers_place_goes_back_to_the_same_app()
    {
        var keyboard = new FakeCardKeyboard { App = 7 };
        return WithCard((replaced, form, clock) =>
        {
            keyboard.App = 0;
            var card = new UnlockCardWindow(form, clock) { Keyboard = keyboard };
            card.ShowOver(replaced);
            WindowInput.Deactivate(replaced);
            replaced.Close();
            WindowInput.Drain();
            Assert.Equal(0, keyboard.GivenTo);

            card.Close();
            Assert.Equal(7, keyboard.GivenTo);
        }, keyboard);
    }

    /// <summary>Touch ID's own prompt takes the keyboard; refused there, the card takes it back for the password, and leaves it in an app the person went to meanwhile.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_refused_Touch_ID_leaves_the_card_with_the_keyboard_unless_the_person_moved(bool moved) => WithTouchId(async (card, form, keyboard, prompt) =>
    {
        WindowInput.Deactivate(card);
        var taken = keyboard.Taken;
        keyboard.App = moved ? 9 : 7;
        prompt.Answer(KeyOutcome.Cancelled);

        await Eventually.HoldsAsync(() => { WindowInput.Drain(); return !form.Busy; }, TimeSpan.FromSeconds(10), "the refusal never reached the card");
        Assert.Equal(moved ? taken : taken + 1, keyboard.Taken);
        Assert.Equal(!moved, card.IsActive);
        card.Close();
    });

    /// <summary>Windows Hello's window is in front as the card loses the keyboard to it, and is gone by the time the card closes.</summary>
    [Fact]
    public Task Windows_Hellos_own_window_is_never_the_app_to_go_back_to() => WithTouchId(async (card, form, keyboard, prompt) =>
    {
        keyboard.App = 55;
        WindowInput.Deactivate(card);
        prompt.Answer(KeyOutcome.Cancelled);
        await Eventually.HoldsAsync(() => { WindowInput.Drain(); return !form.Busy; }, TimeSpan.FromSeconds(10), "the refusal never reached the card");
        keyboard.App = 0;
        card.Activate();
        WindowInput.Drain();

        card.Close();
        Assert.Equal(7, keyboard.GivenTo);
    });

    /// <summary>A Mac can still name the app left before as the card loses the keyboard, so the app in use is read again as the card takes it back.</summary>
    [Fact]
    public Task The_app_in_use_is_read_again_as_the_card_takes_the_keyboard_back()
    {
        var keyboard = new FakeCardKeyboard { App = 7 };
        return WithCard((card, _, _) =>
        {
            WindowInput.Deactivate(card);
            keyboard.App = 9;
            card.Activate();
            WindowInput.Drain();
            card.Close();
            Assert.Equal(9, keyboard.GivenTo);
        }, keyboard);
    }

    /// <summary>A key that types nothing, as Shift held for a capital, is typing under way too, so the second starts again from it.</summary>
    [Theory]
    [InlineData(Key.LeftShift)]
    [InlineData(Key.Back)]
    [InlineData(Key.Left)]
    public Task A_key_that_types_nothing_starts_the_second_again(Key key) => WithCard((card, _, clock) =>
    {
        clock.Advance(UnlockCardWindow.ArmingDelay * 0.75);
        Press(card, key);
        clock.Advance(UnlockCardWindow.ArmingDelay * 0.75);
        WindowInput.Drain();
        AssertNotReady(card);

        clock.Advance(UnlockCardWindow.ArmingDelay * 0.25);
        WindowInput.Drain();
        AssertReady(card);
    });

    /// <summary>A stall longer than the second leaves keys and the second's end waiting together; the keys come first, so they still count as typed too soon.</summary>
    [Fact]
    public Task Keys_queued_through_a_stall_come_before_the_card_is_ready() => WithCard((card, _, clock) =>
    {
        var ready = true;
        clock.Advance(UnlockCardWindow.ArmingDelay);
        Dispatcher.UIThread.Post(() =>
        {
            ready = card.IsArmed;
            Press(card, Key.A);
        }, DispatcherPriority.Input);
        WindowInput.Drain();

        Assert.False(ready, "the card was ready before the keys typed during the stall");
        AssertNotReady(card);
    });

    private static void Press(UnlockCardWindow card, Key key) =>
        card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });

    /// <summary>Runs <paramref name="test"/> on a ready card over app 7 whose Use Touch ID was pressed, the system's prompt still up.</summary>
    private static Task WithTouchId(Func<UnlockCardWindow, UnlockViewModel, FakeCardKeyboard, HeldPrompt, Task> test) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        var touchId = new FakeQuickUnlockKeys();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home, quickUnlock: touchId);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        session.Lock(VaultLockReason.Manual);
        using var form = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        var keyboard = new FakeCardKeyboard { App = 7 };
        var card = new UnlockCardWindow(form, clock) { Keyboard = keyboard, Clock = clock };
        card.ShowOver();
        WindowInput.Drain();
        clock.Advance(UnlockCardWindow.ArmingDelay);
        WindowInput.Drain();
        touchId.Response = KeyOutcome.Cancelled;
        using var prompt = new HeldPrompt(touchId);

        WindowInput.Tap(card, card.FindControl<Button>("CardQuickUnlock")!);
        await Eventually.HoldsAsync(() => prompt.IsUp, TimeSpan.FromSeconds(10), "Touch ID asked nothing");
        await test(card, form, keyboard, prompt);
    });

    /// <summary>Avalonia's own library, loaded with no window: its panel can stand in for its window, which the card relies on to take the keyboard on a Mac.</summary>
    [Fact]
    public void Avalonias_panel_lays_out_as_its_window_does()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only a Mac has it");
        System.Runtime.InteropServices.NativeLibrary.Load("libAvaloniaNative", typeof(Avalonia.AvaloniaNativePlatformExtensions).Assembly, null);

        Assert.True(MacCardKeyboard.LayOutAlike());
    }

    private static void AssertNotReady(UnlockCardWindow card)
    {
        var password = card.FindControl<MaskedInput>("Password")!;
        Assert.False(card.IsArmed);
        Assert.False(password.IsEffectivelyEnabled, "the box looked ready while it took no key");
        Assert.NotEqual(card.FindResource(card.ActualThemeVariant, "AccentButtonBackground"), Face(card, "CardUnlock"));
        Assert.False(password.IsKeyboardFocusWithin, "the box showed its caret and line while it took no key");
    }

    private static object? Face(UnlockCardWindow card, string button) =>
        card.FindControl<Button>(button)!.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First().Background;

    private static void AssertReady(UnlockCardWindow card)
    {
        Assert.True(card.IsArmed);
        Assert.Same(card.FindControl<MaskedInput>("Password")!.Editor, card.FocusManager!.GetFocusedElement());
    }

    private static Task WithCard(Action<UnlockCardWindow, UnlockViewModel, ManualClock> test, FakeCardKeyboard? keyboard = null) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        using var form = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var card = new UnlockCardWindow(form, clock) { Keyboard = keyboard ?? new FakeCardKeyboard() };
        card.ShowOver();
        WindowInput.Drain();
        test(card, form, clock);
        card.Close();
    });

    private static void AssertPasswordNames(MaskedInput password, TextBlock label)
    {
        Assert.Same(label, AutomationProperties.GetLabeledBy(password));
        Assert.Same(label, AutomationProperties.GetLabeledBy(password.Editor!));
        Assert.Equal(Strings.TypeTheVaultPassword, ControlAutomationPeer.CreatePeerForElement(password).GetName());
        Assert.Equal(Strings.TypeTheVaultPassword, ControlAutomationPeer.CreatePeerForElement(password.Editor!).GetName());
    }

    /// <summary>A system that gives the keyboard or keeps it, while the window is told it is active either way.</summary>
    private sealed class FakeCardKeyboard : ICardKeyboard
    {
        internal bool Gives { get; set; } = true;

        internal nint App { get; set; }

        internal nint GivenTo { get; private set; }

        internal int Taken { get; private set; }

        public void Show(Window card)
        {
            card.Show();
            Take(card);
        }

        public void Take(Window card)
        {
            Taken++;
            card.Activate();
        }

        public bool Holds(Window card) => Gives && card.IsActive;

        public nint InUse() => App;

        public void GiveBack(nint earlier) => GivenTo = earlier;
    }
}
