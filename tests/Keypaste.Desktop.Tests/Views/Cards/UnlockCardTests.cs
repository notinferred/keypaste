using System.Runtime.InteropServices;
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
using Keypaste.Desktop.Tests.Platform;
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
        session.TurnedOnEarlier(fixture.Path_);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        Assert.Equal(quick, session.CanResume(session.VaultPath));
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

        Assert.Same(card, card.FocusManager!.GetFocusedElement());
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
        Assert.Same(card, card.FocusManager!.GetFocusedElement());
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
        var keyboard = new FakeWindowKeyboard { Gives = false };
        return WithCard((card, form, clock) =>
        {
            Assert.True(card.IsActive);
            clock.Advance(UnlockCardWindow.ArmingDelay * 3);
            WindowInput.Drain();
            AssertNotReady(card);

            keyboard.Gives = true;
            clock.Advance(KeyboardHold.SlowPoll);
            WindowInput.Drain();
            AssertNotReady(card);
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
        var keyboard = new FakeWindowKeyboard { App = 7 };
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
        var keyboard = new FakeWindowKeyboard { App = 7 };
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
        var keyboard = new FakeWindowKeyboard { App = 7 };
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

    /// <summary>
    /// A press on the password's row, on the line that asks for it as on the box, once the card has been up for its first second, is the
    /// person choosing the card, so what they type next is kept from its first letter: on a Mac's panel and on Windows the keyboard is there by the
    /// press, under an X11 window manager just after it.
    /// </summary>
    [Theory]
    [InlineData("CardPasswordPrompt", true)]
    [InlineData("CardPasswordPrompt", false)]
    [InlineData("Password", true)]
    [InlineData("Password", false)]
    public Task A_press_on_the_line_or_the_box_makes_the_box_ready_at_once(string part, bool keyboardFirst)
    {
        var keyboard = new FakeWindowKeyboard { Gives = false };
        return WithCard((card, form, clock) =>
        {
            clock.Advance(UnlockCardWindow.ArmingDelay * 2);
            WindowInput.Drain();
            WindowInput.Type(card, "before");
            Assert.Equal(Strings.ClickHereThenTypeTheVaultPassword, Prompt(card).Text);
            AssertNotReady(card);

            keyboard.Gives = keyboardFirst;
            WindowInput.Press(card, card.FindControl<Control>(part)!);
            WindowInput.Release(card, card.FindControl<Control>(part)!);

            if (!keyboardFirst)
            {
                Assert.False(card.IsArmed, "the box was ready without the keyboard");
                WindowInput.Type(card, "between");
                keyboard.Gives = true;
                clock.Advance(KeyboardHold.Poll);
                WindowInput.Drain();
            }

            AssertReady(card);
            Assert.Equal(Strings.TypeTheVaultPassword, Prompt(card).Text);
            WindowInput.Type(card, TempVault.Password);
            Assert.Equal(TempVault.Password.Length, form.MaskedLength);
        }, keyboard);
    }

    /// <summary>However long the card has waited for its click, the keyboard that follows it is noticed at once, so no letter is lost.</summary>
    [Fact]
    public Task A_press_after_a_long_wait_is_followed_closely()
    {
        var keyboard = new FakeWindowKeyboard { Gives = false };
        return WithCard((card, form, clock) =>
        {
            clock.Advance(KeyboardHold.Settled + KeyboardHold.SlowPoll);
            WindowInput.Drain();
            PressRow(card);
            keyboard.Gives = true;
            clock.Advance(KeyboardHold.Poll);
            WindowInput.Drain();

            AssertReady(card);
            WindowInput.Type(card, TempVault.Password);
            Assert.Equal(TempVault.Password.Length, form.MaskedLength);
        }, keyboard);
    }

    /// <summary>A press as the card appears may have been meant for what it covers, so it counts for nothing, then or later.</summary>
    [Fact]
    public Task A_press_in_the_first_second_gives_nothing_early() => WithCard((card, form, clock) =>
    {
        clock.Advance(UnlockCardWindow.ArmingDelay * 0.5);
        PressRow(card);
        AssertNotReady(card);
        WindowInput.Type(card, "too soon");
        clock.Advance(UnlockCardWindow.ArmingDelay * 0.75);
        WindowInput.Drain();
        AssertNotReady(card);

        clock.Advance(UnlockCardWindow.ArmingDelay * 0.25);
        WindowInput.Drain();
        AssertReady(card);
        Assert.Equal(0, form.MaskedLength);
    });

    /// <summary>Only a press on the row hurries the box: one elsewhere on the card, a key, or the keyboard coming by itself leaves it its second.</summary>
    [Fact]
    public Task Nothing_but_a_press_on_the_row_makes_the_box_ready_early()
    {
        var keyboard = new FakeWindowKeyboard { Gives = false };
        return WithCard((card, form, clock) =>
        {
            clock.Advance(UnlockCardWindow.ArmingDelay * 2);
            WindowInput.Drain();
            keyboard.Gives = true;
            WindowInput.Press(card, card.FindControl<TextBlock>("CardTitle")!);
            WindowInput.Release(card, card.FindControl<TextBlock>("CardTitle")!);
            clock.Advance(KeyboardHold.Poll);
            WindowInput.Drain();
            Press(card, Key.Tab);
            WindowInput.Type(card, "early");
            AssertNotReady(card);

            WindowInput.Deactivate(card);
            card.Activate();
            WindowInput.Drain();
            AssertNotReady(card);
            Assert.Equal(0, form.MaskedLength);
        }, keyboard);
    }

    /// <summary>
    /// Past its first second a card the system gives no keyboard says to click it, in the line that asks for the password, told once to a screen
    /// reader; with the keyboard it says what it always said, and nothing in the card moves.
    /// </summary>
    [Fact]
    public Task The_line_over_the_box_says_to_click_while_typing_goes_elsewhere()
    {
        var keyboard = new FakeWindowKeyboard { Gives = false };
        return WithCard((card, _, clock) =>
        {
            Assert.Equal(Strings.TypeTheVaultPassword, Prompt(card).Text);
            Assert.Null(Announcer.GetSays(Prompt(card)));
            var (line, height) = (Prompt(card).Bounds.Height, card.Bounds.Height);

            clock.Advance(UnlockCardWindow.ArmingDelay);
            WindowInput.Drain();
            DrawnFrame.AssertDrawn(card);
            Assert.Equal(Strings.ClickHereThenTypeTheVaultPassword, Prompt(card).Text);
            Assert.Equal(Strings.ClickHereThenTypeTheVaultPassword, Announcer.GetSays(Prompt(card)));
            Assert.Equal((line, height), (Prompt(card).Bounds.Height, card.Bounds.Height));

            keyboard.Gives = true;
            clock.Advance(KeyboardHold.Poll);
            WindowInput.Drain();
            Assert.Equal(Strings.TypeTheVaultPassword, Prompt(card).Text);
            Assert.Null(Announcer.GetSays(Prompt(card)));
        }, keyboard);
    }

    /// <summary>Where Touch ID or Windows Hello leads, its line asks for the click too, but not while the system's own prompt has the keyboard.</summary>
    [Fact]
    public Task The_line_under_Touch_ID_says_to_click_too() => WithTouchId(async (card, form, keyboard, prompt) =>
    {
        WindowInput.Deactivate(card);
        Assert.Equal(Strings.OrTypeTheVaultPassword, Prompt(card).Text);
        keyboard.App = 9;
        prompt.Answer(KeyOutcome.Cancelled);
        await Eventually.HoldsAsync(() => { WindowInput.Drain(); return !form.Busy; }, TimeSpan.FromSeconds(10), "the refusal never reached the card");
        Assert.Equal(Strings.OrClickHereThenTypeTheVaultPassword, Prompt(card).Text);
        card.Close();
        Assert.False(form.CardAwaitsClick);
    });

    /// <summary>Windows names keypaste as the app in use by the time a click has given the card the keyboard, so each app is noted as the person goes to it.</summary>
    [Fact]
    public Task A_card_clicked_from_another_app_gives_the_keyboard_back_there()
    {
        var keyboard = new FakeWindowKeyboard { App = 7, Gives = false };
        return WithCard((card, _, _) =>
        {
            // Told late, with the card already in front.
            keyboard.App = 0;
            keyboard.CameInFront!(9);
            keyboard.Gives = true;
            card.Activate();
            WindowInput.Drain();
            card.Close();
            Assert.Equal(9, keyboard.GivenTo);
        }, keyboard);
    }

    /// <summary>keypaste's window can ask for Windows Hello while the card is up, whose prompt is no app to give the keyboard back to.</summary>
    [Fact]
    public Task A_system_prompt_the_card_did_not_ask_for_is_no_app_to_go_back_to()
    {
        var keyboard = new FakeWindowKeyboard { App = 7 };
        return WithCard((card, _, _) =>
        {
            keyboard.AsksSystem = true;
            WindowInput.Deactivate(card);
            card.Activate();
            keyboard.AsksSystem = false;
            keyboard.App = 0;
            WindowInput.Drain();
            card.Close();
            Assert.Equal(7, keyboard.GivenTo);
        }, keyboard);
    }

    /// <summary>Windows can fire a timer a few milliseconds early, which once left the line without its click for as long as the card was up.</summary>
    [Fact]
    public Task A_first_second_that_ends_a_moment_early_still_says_to_click() => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        using var form = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var keyboard = new FakeWindowKeyboard { App = 7, Gives = false };
        var card = new UnlockCardWindow(form, new EarlyTimers(clock)) { Keyboard = keyboard };
        card.ShowOver();
        WindowInput.Drain();
        clock.Advance(UnlockCardWindow.ArmingDelay - EarlyTimers.By);
        WindowInput.Drain();
        Assert.Equal(Strings.ClickHereThenTypeTheVaultPassword, Prompt(card).Text);

        keyboard.Gives = true;
        WindowInput.Press(card, Prompt(card));
        WindowInput.Drain();
        AssertReady(card);
        card.Close();
    });

    /// <summary>A screen reader is told to click first, and once the card has the keyboard nothing left in the window still asks for it.</summary>
    [Fact]
    public Task A_screen_reader_is_told_to_click_until_the_click()
    {
        var keyboard = new FakeWindowKeyboard { App = 7, Gives = false };
        return WithCard((card, _, clock) =>
        {
            clock.Advance(UnlockCardWindow.ArmingDelay);
            WindowInput.Drain();
            var live = card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("live"));
            Assert.Equal(Strings.ClickHereThenTypeTheVaultPassword, live.Text);
            keyboard.Gives = true;
            WindowInput.Press(card, Prompt(card));
            WindowInput.Drain();
            Assert.Equal(string.Empty, live.Text);
        }, keyboard);
    }

    /// <summary>What a screen reader is given of the card: its words, its box by name and its button, and never what is typed.</summary>
    [Fact]
    public Task A_screen_reader_is_given_the_cards_parts_and_not_the_password() => WithCard((card, _, clock) =>
    {
        clock.Advance(UnlockCardWindow.ArmingDelay);
        WindowInput.Drain();
        const string sample = "demo-card-value";
        WindowInput.Type(card, sample);
        var parts = Parts(ControlAutomationPeer.CreatePeerForElement(card)).ToList();

        Assert.Contains(parts, part => part.GetName() == card.FindControl<TextBlock>("CardTitle")!.Text);
        Assert.Contains(parts, part => part.GetName() == Strings.TypeTheVaultPassword && part.IsKeyboardFocusable() && part.IsEnabled());
        Assert.Contains(parts, part => part.GetName() == Strings.Unlock && part.GetAutomationControlType() == AutomationControlType.Button);
        AutomationSurface.AssertNothingExposes(card, sample);
    });

    private static IEnumerable<AutomationPeer> Parts(AutomationPeer peer) => peer.GetChildren().SelectMany(child => Parts(child).Prepend(child));

    private static TextBlock Prompt(UnlockCardWindow card) => card.FindControl<TextBlock>("CardPasswordPrompt")!;

    private static void PressRow(UnlockCardWindow card)
    {
        var row = card.FindControl<StackPanel>("CardPasswordRow")!;
        WindowInput.Press(card, row);
        WindowInput.Release(card, row);
    }

    private static void Press(UnlockCardWindow card, Key key) =>
        card.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });

    /// <summary>Runs <paramref name="test"/> on a ready card over app 7 whose Use Touch ID was pressed, the system's prompt still up.</summary>
    private static Task WithTouchId(Func<UnlockCardWindow, UnlockViewModel, FakeWindowKeyboard, HeldPrompt, Task> test) => HeadlessSession.On(async () =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        var touchId = new FakeQuickUnlockKeys();
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home, quickUnlock: touchId);
        session.TurnedOnEarlier(fixture.Path_);
        using var master = TempVault.Secret(TempVault.Password);
        Assert.Equal(UnlockOutcome.Opened, session.TryUnlock(fixture.Path_, master.Value));
        session.Lock(VaultLockReason.Manual);
        using var form = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { }, lockedBy: VaultLockReason.Manual);
        var keyboard = new FakeWindowKeyboard { App = 7 };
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

    /// <summary>
    /// The card's class on a Mac, on an instance no window server knows: still the panel that takes the keyboard, and Avalonia's window to
    /// Avalonia, which gives a screen reader nothing of a window that is not.
    /// </summary>
    [Fact]
    public void The_cards_panel_is_avalonias_window_to_a_screen_reader()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only a Mac has it");
        NativeLibrary.Load("libAvaloniaNative", typeof(AvaloniaNativePlatformExtensions).Assembly, null);

        Assert.Equal((false, true, false), Kinds(NamedClass("AvnPanel")));
        Assert.Equal((true, true, false), Kinds(MacWindowKeyboard.CardPanel()));

        static (bool AvaloniasWindow, bool Panel, bool Button) Kinds(nint type)
        {
            var instance = NewInstance(type, 0);
            return (Is("AvnWindow"), Is("NSPanel"), Is("NSButton"));

            bool Is(string kind) => (byte)Ask(instance, NamedSelector("isKindOfClass:"), NamedClass(kind)) != 0;
        }
    }

    /// <summary>Cards come up under keypaste's menu bar icon, whose window is known even with a class AppKit puts on it to observe it.</summary>
    [Fact]
    public void The_menu_bar_icons_window_is_known_by_its_kind()
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "only a Mac has it");
        NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit");
        var observed = AllocateClass(NamedClass("NSStatusBarWindow"), "KeypasteTestsObservedStatusBarWindow", 0);
        RegisterClass(observed);

        Assert.True(MacStatusItem.IsStatusBar(NewInstance(NamedClass("NSStatusBarWindow"), 0)));
        Assert.True(MacStatusItem.IsStatusBar(NewInstance(observed, 0)));
        Assert.False(MacStatusItem.IsStatusBar(NewInstance(NamedClass("NSWindow"), 0)));
        Assert.False(MacStatusItem.IsStatusBar(0));
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_allocateClassPair", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint AllocateClass(nint superclass, string name, nuint extraBytes);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_registerClassPair")]
    private static extern void RegisterClass(nint type);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint NamedClass(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern nint NamedSelector(string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "class_createInstance")]
    private static extern nint NewInstance(nint type, nuint extraBytes);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint Ask(nint receiver, nint selector, nint argument);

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

    private static Task WithCard(Action<UnlockCardWindow, UnlockViewModel, ManualClock> test, FakeWindowKeyboard? keyboard = null) => HeadlessSession.On(() =>
    {
        using var fixture = new TempVault();
        fixture.RememberSelf();
        var clock = new ManualClock(AppClock.Start);
        using var session = new AppVaultSession(CheapKeyDerivation.Policy, clock, home: fixture.Home);
        using var form = new UnlockViewModel(session, fixture.Home, new FakeVaultFilePicker(), () => { });
        var card = new UnlockCardWindow(form, clock) { Keyboard = keyboard ?? new FakeWindowKeyboard() };
        card.ShowOver();
        WindowInput.Drain();
        test(card, form, clock);
        card.Close();
    });

    /// <summary>A clock whose timers fire a few milliseconds before their time, as Windows' can.</summary>
    private sealed class EarlyTimers(ManualClock clock) : TimeProvider
    {
        internal static readonly TimeSpan By = TimeSpan.FromMilliseconds(5);

        public override long TimestampFrequency => clock.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => clock.GetUtcNow();

        public override long GetTimestamp() => clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            clock.CreateTimer(callback, state, dueTime > By ? dueTime - By : dueTime, period);
    }

    private static void AssertPasswordNames(MaskedInput password, TextBlock label)
    {
        Assert.Same(label, AutomationProperties.GetLabeledBy(password));
        Assert.Same(label, AutomationProperties.GetLabeledBy(password.Editor!));
        Assert.Equal(Strings.TypeTheVaultPassword, ControlAutomationPeer.CreatePeerForElement(password).GetName());
        Assert.Equal(Strings.TypeTheVaultPassword, ControlAutomationPeer.CreatePeerForElement(password.Editor!).GetName());
    }
}
