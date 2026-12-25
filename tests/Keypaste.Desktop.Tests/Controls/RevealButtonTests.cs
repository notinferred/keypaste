using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// The Reveal toggle: one activation of any kind shows its cell's value, the next hides it, it says which it
/// will do with no value in what it says, each way out of a reveal hides the value, its time passing among them.
/// </summary>
[Trait("Level", "UI")]
public sealed class RevealButtonTests
{
    private const string _value = "SENTINEL-REVEAL-BUTTON-41c9";

    [Fact]
    public Task A_click_shows_the_value_and_a_second_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();

        WindowInput.Press(screen.Window, screen.Button);
        Assert.False(screen.Cell.IsRevealed);
        WindowInput.Release(screen.Window, screen.Button);
        Assert.Equal(_value, screen.Cell.Rendered);

        WindowInput.Press(screen.Window, screen.Button);
        WindowInput.Release(screen.Window, screen.Button);
        Assert.Equal(new string('•', RevealedValue.MaskDots), screen.Cell.Rendered);
        Assert.False(screen.Cell.IsRevealed);
    });

    [Theory]
    [InlineData(PhysicalKey.Space)]
    [InlineData(PhysicalKey.Enter)]
    public Task A_key_toggles_the_value_and_focus_stays_on_the_button(PhysicalKey key) => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        screen.Button.Focus();

        screen.Tap(key);
        Assert.True(screen.Cell.IsRevealed);
        Assert.True(screen.Button.IsFocused);

        screen.Tap(key);
        Assert.False(screen.Cell.IsRevealed);
        Assert.True(screen.Button.IsFocused);
    });

    [Fact]
    public Task A_screen_readers_single_activation_toggles_the_value() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        var invoke = ControlAutomationPeer.CreatePeerForElement(screen.Button).GetProvider<IInvokeProvider>();
        Assert.NotNull(invoke);

        invoke.Invoke();
        WindowInput.Drain();
        Assert.True(screen.Cell.IsRevealed);

        invoke.Invoke();
        WindowInput.Drain();
        Assert.False(screen.Cell.IsRevealed);
    });

    [Fact]
    public Task It_says_what_it_will_do_and_no_value() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        var peer = ControlAutomationPeer.CreatePeerForElement(screen.Button);
        Assert.Equal("Reveal the key", peer.GetName());
        Assert.Equal("Reveal", ToolTip.GetTip(screen.Button));

        screen.Button.Focus();
        screen.Tap(PhysicalKey.Space);

        Assert.Equal("Hide the key", peer.GetName());
        Assert.Equal("Hide", ToolTip.GetTip(screen.Button));
        AutomationSurface.AssertNothingExposes(screen.Window, _value);

        screen.Cell.EndReveal();
        Assert.Equal("Reveal the key", peer.GetName());
    });

    [Fact]
    public Task Its_word_and_icon_change_as_well_so_state_is_not_colour_alone() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        screen.Button.ShowsWord = true;
        WindowInput.Drain();
        var panel = screen.Button.GetVisualDescendants().OfType<StackPanel>().Single();
        var icon = Assert.IsType<KpIcon>(panel.Children[0]);
        var word = Assert.IsAssignableFrom<TextBlock>(panel.Children[1]);
        Assert.Equal(("eye", "Reveal"), (icon.Icon, word.Text));
        var (width, reveal) = (screen.Button.Bounds.Width, word.Bounds.Width);
        AssertCentred();

        screen.Cell.BeginReveal();
        WindowInput.Drain();
        Assert.Equal(("eye-off", "Hide"), (icon.Icon, word.Text));
        Assert.True(word.Bounds.Width < reveal, $"Hide takes {word.Bounds.Width}, Reveal {reveal}");
        Assert.Equal(width, screen.Button.Bounds.Width);
        AssertCentred();

        void AssertCentred()
        {
            var start = icon.TranslatePoint(default, screen.Button)!.Value.X;
            var end = screen.Button.Bounds.Width - word.TranslatePoint(new Point(word.Bounds.Width, 0), screen.Button)!.Value.X;
            Assert.Equal(start, end, tolerance: 1);
        }
    });

    [Fact]
    public Task A_button_outside_the_cells_template_shows_the_cell_asking_its_row() => HeadlessSession.On(() =>
    {
        var source = new Source();
        var cell = new RevealedValue { Source = source, MaskedLength = _value.Length, FontSize = 14 };
        var other = new RevealedValue { Source = new Source(), MaskedLength = _value.Length, FontSize = 14 };
        var button = new RevealButton { TargetSource = source, Subject = "the key" };
        var window = new Window
        {
            Width = 400,
            Height = 200,
            Content = new StackPanel
            {
                Children =
                {
                    new Border { Child = other },
                    new Border { Child = cell },
                    new StackPanel { Children = { button } },
                },
            },
        };
        window.Show();
        WindowInput.Drain();
        button.Focus();

        window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
        WindowInput.Drain();
        Assert.True(cell.IsRevealed);
        Assert.False(other.IsRevealed);
        Assert.Equal("Hide the key", AutomationProperties.GetName(button));

        other.BeginReveal();
        Assert.False(cell.IsRevealed);
        Assert.True(other.IsRevealed);
        Assert.Equal("Reveal the key", AutomationProperties.GetName(button));
        window.Close();
    });

    [Fact]
    public Task Only_one_value_shows_at_a_time() => HeadlessSession.On(() =>
    {
        using var first = new Screen();
        using var second = new Screen();

        first.Cell.BeginReveal();
        second.Cell.BeginReveal();

        Assert.False(first.Cell.IsRevealed);
        Assert.True(second.Cell.IsRevealed);
        Assert.Same(second.Cell, RevealedValue.Shown);
    });

    /// <summary>Hide a revealed value after (THREATS T-25): the value goes once it passes, and nothing of it is left waiting.</summary>
    [Fact]
    public Task Its_time_passing_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        var before = screen.Clock.PendingTimers;
        screen.Cell.BeginReveal();
        Assert.Equal(before + 1, screen.Clock.PendingTimers);

        screen.Pass(Mask.HideRevealedAfter - TimeSpan.FromSeconds(1));
        Assert.Equal(_value, screen.Cell.Rendered);

        screen.Pass(TimeSpan.FromSeconds(1));
        Assert.False(screen.Cell.IsRevealed, "Hide a revealed value after left the value shown");
        Assert.True(screen.Cell.TimedOut);
        Assert.Null(RevealedValue.Shown);
        Assert.Equal(before, screen.Clock.PendingTimers);
    });

    [Fact]
    public Task A_value_hidden_and_shown_again_has_its_whole_time() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        var before = screen.Clock.PendingTimers;
        screen.Cell.BeginReveal();
        screen.Pass(Mask.HideRevealedAfter - TimeSpan.FromSeconds(1));
        screen.Cell.EndReveal();
        Assert.Equal(before, screen.Clock.PendingTimers);

        screen.Cell.BeginReveal();
        screen.Pass(Mask.HideRevealedAfter - TimeSpan.FromSeconds(1));
        Assert.True(screen.Cell.IsRevealed, "the first reveal's time hid the second");
        Assert.False(screen.Cell.TimedOut);

        screen.Pass(TimeSpan.FromSeconds(1));
        Assert.False(screen.Cell.IsRevealed);
    });

    /// <summary>A value moving on by itself, as a one-time code does, stays no longer for it; one the person is typing or generating starts its time again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Only_a_change_by_the_persons_hand_starts_its_time_again(bool byHand) => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        screen.Row.ChangesByHand = byHand;
        screen.Cell.BeginReveal();

        screen.Pass(Mask.HideRevealedAfter - TimeSpan.FromSeconds(1));
        screen.Row.MoveOn();
        screen.Pass(TimeSpan.FromSeconds(1));
        Assert.Equal(byHand, screen.Cell.IsRevealed);

        screen.Pass(Mask.HideRevealedAfter);
        Assert.False(screen.Cell.IsRevealed);
    });

    [Fact]
    public Task Leaving_the_tree_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        screen.Cell.BeginReveal();

        screen.Window.Content = null;
        WindowInput.Drain();

        Assert.False(screen.Cell.IsRevealed);
        Assert.Null(RevealedValue.Shown);
    });

    [Fact]
    public Task The_window_losing_focus_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        screen.Cell.BeginReveal();

        WindowInput.Deactivate(screen.Window);

        Assert.False(screen.Cell.IsRevealed);
    });

    [Fact]
    public Task Minimizing_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        screen.Cell.BeginReveal();

        screen.Window.WindowState = WindowState.Minimized;
        WindowInput.Drain();

        Assert.False(screen.Cell.IsRevealed);
    });

    [Fact]
    public Task Hiding_the_window_hides_it() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        screen.Cell.BeginReveal();

        screen.Window.Hide();
        WindowInput.Drain();

        Assert.False(screen.Cell.IsRevealed);
    });

    [Fact]
    public Task A_panel_hiding_the_cell_hides_the_value_for_when_it_comes_back() => HeadlessSession.On(() =>
    {
        using var screen = new Screen();
        var panel = Assert.IsType<StackPanel>(screen.Window.Content);
        screen.Cell.BeginReveal();

        panel.IsVisible = false;
        WindowInput.Drain();
        Assert.False(screen.Cell.IsRevealed);

        panel.IsVisible = true;
        WindowInput.Drain();
        Assert.False(screen.Cell.IsRevealed);
    });

    /// <summary>A list reusing a row's controls for another row: one row's value must never stay under the next one's name.</summary>
    [Fact]
    public Task A_template_recycled_onto_another_row_hides_the_value() => HeadlessSession.On(() =>
    {
        var row = new Source();
        var next = new Source();
        var items = new ItemsControl
        {
            ItemsSource = new[] { row },
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Source>((source, _) => new RevealedValue { Source = source, MaskedLength = _value.Length }),
        };
        var window = new Window { Content = items };
        window.Show();
        WindowInput.Drain();
        var cell = items.GetVisualDescendants().OfType<RevealedValue>().Single();
        cell.BeginReveal();
        Assert.True(cell.IsRevealed);

        cell.Source = next;
        Assert.False(cell.IsRevealed);
        Assert.Equal(1, row.ConcealCount);
        Assert.Null(RevealedValue.Shown);
        window.Close();
    });

    private sealed class Screen : IDisposable
    {
        internal Screen()
        {
            Cell = new RevealedValue { Source = Row, MaskedLength = _value.Length, FontSize = 14 };
            Button = new RevealButton { Target = Cell, Subject = "the key" };
            Other = new Button { Content = "Elsewhere" };
            Window = new Window
            {
                Width = 400,
                Height = 200,
                Content = new StackPanel { Children = { Cell, Button, Other } },
            };
            Window.SetValue(CopyableValue.ClockProperty, Clock);
            Window.Show();
            WindowInput.Drain();
        }

        internal ManualClock Clock { get; } = new();

        internal Window Window { get; }

        internal Source Row { get; } = new();

        internal RevealedValue Cell { get; }

        internal RevealButton Button { get; }

        internal Button Other { get; }

        internal void Pass(TimeSpan time)
        {
            Clock.Advance(time);
            WindowInput.Drain();
        }

        internal void Tap(PhysicalKey key)
        {
            Window.KeyPressQwerty(key, RawInputModifiers.None);
            Window.KeyReleaseQwerty(key, RawInputModifiers.None);
            WindowInput.Drain();
        }

        public void Dispose() => Window.Close();
    }

    private sealed class Source : IRevealSource
    {
        internal int ConcealCount { get; private set; }

        public int MaskedLength => _value.Length;

        public string? Reveal() => _value;

        public void Conceal() => ConcealCount++;

        public bool ChangesByHand { get; set; }

        public event EventHandler? Changed;

        internal void MoveOn() => Changed?.Invoke(this, EventArgs.Empty);
    }
}
