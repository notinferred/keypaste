using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>Where the keyboard goes as a sheet's parts come and go while it is open.</summary>
[Trait("Level", "UI")]
public sealed class WindowSheetTests
{
    public static MatrixTheoryData<string, string, int, bool, NavigationMethod> Waits { get; } =
        new(
            ["box", "confirm"], ["at once", "late", "later than the wait"], [1, 4], [false, true], [NavigationMethod.Tab, NavigationMethod.Pointer]);

    /// <summary>Disconnect opens on its foot and shows a form with buttons of its own once its plan is read, however long that takes.</summary>
    [Fact]
    public Task The_keyboard_follows_a_foot_that_gives_way_to_a_form() => HeadlessSession.On(() =>
    {
        var opener = new Button { Content = "Open" };
        var cancel = new Button { Content = "Cancel" };
        var form = new StackPanel { IsVisible = false, Children = { cancel, new Button { Content = "Remove" } } };
        var buttons = new StackPanel { Children = { new Button { Content = "Done" } } };
        var foot = new Panel { Children = { buttons } };
        var sheet = new WindowSheet { TakesKeyboard = true, Foot = buttons, Sheet = new StackPanel { Children = { form, foot } } };
        var window = new Window { Width = 400, Height = 300, Content = new Panel { Children = { opener, sheet } } };
        window.Show();

        try
        {
            opener.Focus(NavigationMethod.Tab);
            sheet.IsOpen = true;
            WindowInput.Drain();
            Assert.True(buttons.Children[0].IsFocused);

            form.IsVisible = true;
            foot.IsVisible = false;
            WindowInput.Drain();
            Assert.True(cancel.IsFocused);

            sheet.IsOpen = false;
            WindowInput.Drain();
            Assert.True(opener.IsFocused);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>A save refused at once or after a while, alone or again and again, gives the keyboard back to what had it, with a box's caret where it was.</summary>
    [Theory]
    [MemberData(nameof(Waits))]
    public Task What_had_the_keyboard_has_it_after_a_wait(string holder, string ends, int times, bool offFirst, NavigationMethod by) => HeadlessSession.On(() =>
    {
        using var shown = new Waiting();
        Control held = holder == "box" ? shown.Box : shown.Confirm;
        held.Focus(by);
        (shown.Box.SelectionStart, shown.Box.SelectionEnd) = (2, 2);
        WindowInput.Drain();

        for (var time = 0; time < times; time++)
        {
            // A command turns its button off just before the sheet waits, or just after.
            shown.Confirm.IsEnabled = !offFirst;
            shown.Sheet.IsWaiting = true;
            shown.Confirm.IsEnabled = false;

            if (ends != "at once")
            {
                WindowInput.Drain();
                Assert.True(shown.Scrim.IsKeyboardFocusWithin, "the page behind has the keyboard");
            }

            if (ends == "later than the wait")
            {
                shown.Sheet.IsWaiting = false;
                Dispatcher.UIThread.Post(() => shown.Confirm.IsEnabled = true);
            }
            else
            {
                shown.Confirm.IsEnabled = true;
                shown.Sheet.IsWaiting = false;
            }

            WindowInput.Drain();
            Assert.True(held.IsFocused, $"time {time + 1}: the keyboard is on {(shown.Window.FocusManager!.GetFocusedElement() as ContentControl)?.Content}");
            Assert.Equal((2, 2), (shown.Box.SelectionStart, shown.Box.SelectionEnd));
            Assert.False(shown.Scrim.Focusable);
        }
    });

    /// <summary>One refusal straight after another, before the keyboard came back from the first.</summary>
    [Fact]
    public Task A_second_wait_at_once_still_gives_the_keyboard_back() => HeadlessSession.On(() =>
    {
        using var shown = new Waiting();
        shown.Box.Focus(NavigationMethod.Tab);
        (shown.Box.SelectionStart, shown.Box.SelectionEnd) = (1, 3);

        for (var time = 0; time < 3; time++)
        {
            shown.Sheet.IsWaiting = true;
            shown.Sheet.IsWaiting = false;
        }

        WindowInput.Drain();
        Assert.True(shown.Box.IsFocused);
        Assert.Equal((1, 3), (shown.Box.SelectionStart, shown.Box.SelectionEnd));
    });

    /// <summary>A button off a moment before the sheet waits has the keyboard after, though the foot's first button stood in for it meanwhile.</summary>
    [Fact]
    public Task A_button_off_before_the_wait_still_gets_the_keyboard_back() => HeadlessSession.On(() =>
    {
        using var shown = new Waiting();
        shown.Confirm.Focus(NavigationMethod.Tab);
        shown.Confirm.IsEnabled = false;
        WindowInput.Drain();
        Assert.True(shown.Cancel.IsFocused);

        shown.Sheet.IsWaiting = true;
        WindowInput.Drain();
        shown.Confirm.IsEnabled = true;
        shown.Sheet.IsWaiting = false;
        WindowInput.Drain();
        Assert.True(shown.Confirm.IsFocused);
    });

    /// <summary>A card in front, opened before the sheet waits, during the wait or before a sheet opens or closes, keeps what is typed into it, and the sheet has the keyboard once its window is in front again.</summary>
    [Theory]
    [InlineData("before the wait", true)]
    [InlineData("before the wait", false)]
    [InlineData("during the wait", true)]
    [InlineData("during the wait", false)]
    [InlineData("before it opens", true)]
    [InlineData("before it closes", true)]
    [InlineData("before its button goes", false)]
    public Task A_card_in_front_keeps_the_keyboard(string opens, bool boxFocused) => HeadlessSession.On(() =>
    {
        using var shown = new Waiting();
        var pressed = 0;
        shown.Confirm.Click += (_, _) => pressed++;
        shown.Cancel.Click += (_, _) => pressed++;
        var typedInCard = new TextBox();
        var card = new Window { Width = 200, Height = 100, Content = typedInCard };
        Control back = shown.Confirm;
        shown.Confirm.Focus(NavigationMethod.Tab);

        try
        {
            switch (opens)
            {
                case "before the wait":
                    OpenCard();
                    shown.Sheet.IsWaiting = true;
                    TypeInCard();
                    shown.Sheet.IsWaiting = false;
                    break;
                case "during the wait":
                    shown.Sheet.IsWaiting = true;
                    OpenCard();
                    TypeInCard();
                    shown.Sheet.IsWaiting = false;
                    break;
                case "before it opens":
                    shown.Sheet.IsOpen = false;
                    WindowInput.Drain();
                    OpenCard();
                    shown.Sheet.IsOpen = true;
                    back = shown.Box;
                    break;
                case "before it closes":
                    OpenCard();
                    shown.Sheet.IsOpen = false;
                    back = shown.Behind;
                    break;
                default:
                    OpenCard();
                    shown.Confirm.IsEnabled = false;
                    back = shown.Cancel;
                    break;
            }

            TypeInCard();
            Assert.Equal(0, pressed);
            Assert.Equal("typed", shown.Box.Text);
            Assert.DoesNotContain(shown.Window.GetVisualDescendants().OfType<Control>(), control => control.IsFocused);
        }
        finally
        {
            card.Close();
        }

        WindowInput.ActivateFromAnotherApp(shown.Window);
        WindowInput.Drain();
        Assert.True(back.IsFocused, $"the keyboard is on {shown.Window.FocusManager!.GetFocusedElement()}");

        void OpenCard()
        {
            card.Show();

            // Some systems still call the window behind active, and a request's card opens with nothing focused: either alone says whose the keyboard is.
            if (boxFocused)
            {
                typedInCard.Focus();
            }
            else
            {
                WindowInput.PutInFront(card, shown.Window);
                card.FocusManager!.Focus(null);
            }

            WindowInput.Drain();
        }

        void TypeInCard()
        {
            WindowInput.Drain();
            typedInCard.Clear();
            Assert.Equal(boxFocused ? typedInCard : null, card.FocusManager!.GetFocusedElement());
            typedInCard.Focus();
            WindowInput.Type(card, "for the card");
            card.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            card.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            card.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            card.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.Equal("for the card", typedInCard.Text);

            if (!boxFocused)
            {
                card.FocusManager!.Focus(null);
            }
        }
    });

    /// <summary>A key pressed here and let go in a card sends no release here, and its next press here works at once.</summary>
    [Fact]
    public Task A_key_let_go_in_a_card_is_not_held_here() => HeadlessSession.On(() =>
    {
        using var shown = new Waiting();
        var pressed = 0;
        shown.Confirm.Click += (_, _) => pressed++;
        shown.Confirm.Focus(NavigationMethod.Tab);
        shown.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shown.Sheet.IsWaiting = true;
        WindowInput.Drain();
        var typedInCard = new TextBox();
        var card = new Window { Width = 200, Height = 100, Content = typedInCard };
        card.Show();
        typedInCard.Focus();
        card.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        card.Close();
        shown.Sheet.IsWaiting = false;
        WindowInput.ActivateFromAnotherApp(shown.Window);
        Assert.True(shown.Confirm.IsFocused);

        shown.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        shown.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.Equal(2, pressed);
    });

    /// <summary>The first button of the foot has it only when what had it is gone or off.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task The_foot_has_the_keyboard_when_what_had_it_is_gone(bool gone, bool atOnce) => HeadlessSession.On(() =>
    {
        using var shown = new Waiting();
        shown.Box.Focus(NavigationMethod.Tab);
        shown.Sheet.IsWaiting = true;

        if (!atOnce)
        {
            WindowInput.Drain();
        }

        if (gone)
        {
            shown.Box.IsVisible = false;
        }
        else
        {
            shown.Box.IsEnabled = false;
        }

        shown.Sheet.IsWaiting = false;
        WindowInput.Drain();
        Assert.True(shown.Cancel.IsFocused);
    });

    /// <summary>The window knows a sheet is open from the sheets themselves: until the last closes, or leaves with the view that declares it.</summary>
    [Fact]
    public Task The_window_counts_every_open_sheet() => HeadlessSession.On(() =>
    {
        var first = new WindowSheet { Sheet = new Button() };
        var second = new WindowSheet { Sheet = new Button(), IsOpen = true };
        var place = new Panel { Children = { first, second } };
        var host = new Panel { Children = { place } };
        WindowSheet.SetHostsSheets(host, true);
        var window = new Window { Width = 400, Height = 300, Content = host };
        window.Show();

        try
        {
            Assert.True(WindowSheet.GetHasOpenSheet(host), "a sheet open from the start is not counted");
            first.IsOpen = true;
            second.IsOpen = false;
            Assert.True(WindowSheet.GetHasOpenSheet(host), "closing one sheet hid the other");
            first.IsOpen = false;
            Assert.False(WindowSheet.GetHasOpenSheet(host));

            second.IsOpen = true;
            host.Children.Remove(place);
            Assert.False(WindowSheet.GetHasOpenSheet(host), "a sheet whose view is gone still counts");
            second.IsOpen = false;
            second.IsOpen = true;
            WindowInput.Drain();
            Assert.False(WindowSheet.GetHasOpenSheet(host));

            host.Children.Add(place);
            Assert.True(WindowSheet.GetHasOpenSheet(host), "a sheet whose view came back is not counted");
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>An open sheet with a box and two buttons, over a page with one of its own.</summary>
    private sealed class Waiting : IDisposable
    {
        internal Waiting()
        {
            var foot = new StackPanel { Children = { Cancel, Confirm } };
            Sheet = new WindowSheet { TakesKeyboard = true, Foot = foot, Sheet = new StackPanel { Children = { Box, foot } } };
            Window = new Window { Width = 400, Height = 300, Content = new Panel { Children = { Behind, Sheet } } };
            Window.Show();
            Behind.Focus(NavigationMethod.Tab);
            Sheet.IsOpen = true;
            WindowInput.Drain();
        }

        internal Button Behind { get; } = new() { Content = "Behind" };

        internal TextBox Box { get; } = new() { Text = "typed" };

        internal Button Cancel { get; } = new() { Content = "Cancel" };

        internal Button Confirm { get; } = new() { Content = "Confirm" };

        internal WindowSheet Sheet { get; }

        internal Window Window { get; }

        internal Border Scrim => Window.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("backdrop"));

        public void Dispose() => Window.Close();
    }
}
