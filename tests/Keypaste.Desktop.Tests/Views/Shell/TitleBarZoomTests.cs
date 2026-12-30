using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// A double-click on the title bar resizes the window and never ends in the search, which that moves under a pointer that stayed: until the
/// pointer moves or a key is pressed, the next double-click there puts the window back and a single click does nothing. Any other press is
/// ordinary, and none is held back. The system's own resize is stood in for by the window's state and width, set between the double-click's two
/// presses as macOS does.
/// </summary>
[Trait("Level", "UI")]
public sealed class TitleBarZoomTests
{
    // In the bar's own room between the search and Generate in the small window, over the search in the large one.
    private static readonly Point _still = new(800, 22);

    [Theory]
    [InlineData(150, 150)]
    [InlineData(150, 300)]
    [InlineData(150, 450)]
    [InlineData(150, 1000)]
    [InlineData(150, 5000)]
    [InlineData(400, 150)]
    [InlineData(400, 450)]
    [InlineData(400, 5000)]
    public Task The_next_double_click_in_place_puts_the_window_back_whenever_it_comes(int between, int later) => Zoomed(between, bar =>
    {
        foreach (var round in new[] { 1, 2 })
        {
            bar.Wait(later);
            bar.Click();
            bar.Wait(between);
            bar.Click();
            Assert.Equal((WindowState.Normal, false), (bar.Window.WindowState, bar.Search.IsFocused));

            if (round == 1)
            {
                bar.Wait(later);
                bar.ZoomByTheBar(between);
            }
        }
    });

    [Fact]
    public Task Presses_too_far_apart_for_a_double_click_do_nothing_in_place() => Zoomed(150, bar =>
    {
        foreach (var wait in new[] { 150, 600, 600, 5000 })
        {
            bar.Wait(wait);
            bar.Click();
            Assert.Equal((WindowState.Maximized, false), (bar.Window.WindowState, bar.Search.IsFocused));
        }
    });

    /// <summary>macOS's Fill resizes the window without ever saying it is maximized, so the window goes back to the size it had.</summary>
    [Fact]
    public Task A_window_that_fills_the_screen_and_is_not_maximized_goes_back_too() => With(bar =>
    {
        bar.ZoomByTheBar(150, WindowState.Normal);
        bar.Wait(300);
        bar.Click();
        Assert.False(bar.Search.IsFocused, "the first press opened the search");
        bar.Wait(150);
        bar.Click();
        WindowInput.Drain();

        Assert.Equal((Bar.Small, WindowState.Normal), (bar.Window.ClientSize.Width, bar.Window.WindowState));
        Assert.False(bar.Search.IsFocused);
    });

    [Fact]
    public Task Once_the_pointer_moves_a_click_takes_the_search_and_every_letter_after_it() => Zoomed(150, bar =>
    {
        bar.Window.MouseMove(_still + new Vector(-6, 0));
        bar.Window.MouseMove(_still);
        bar.Click();
        Assert.True(bar.Search.IsFocused, "a click on the search did not take it");
        WindowInput.Type(bar.Window, "github");
        Assert.Equal("github", bar.Search.Text);

        // Taken, the search has its own double-click, which selects a word.
        bar.Click();
        bar.Wait(150);
        bar.Click();
        Assert.Equal(WindowState.Maximized, bar.Window.WindowState);
    });

    [Fact]
    public Task Moving_between_the_two_presses_ends_the_double_click() => Zoomed(150, bar =>
    {
        bar.Wait(600);
        bar.Click();
        bar.Window.MouseMove(_still + new Vector(-6, 0));
        bar.Window.MouseMove(_still);
        bar.Wait(150);
        bar.Click();

        Assert.Equal((WindowState.Maximized, true), (bar.Window.WindowState, bar.Search.IsFocused));
    });

    [Fact]
    public Task A_key_gives_the_spot_back_to_the_search() => Zoomed(150, bar =>
    {
        bar.Window.KeyPress(Key.LeftShift, RawInputModifiers.None, PhysicalKey.ShiftLeft, null);
        bar.Click();

        Assert.True(bar.Search.IsFocused, "a click on the search did not take it");
    });

    [Fact]
    public Task The_buttons_in_the_search_take_their_click() => Zoomed(150, bar =>
    {
        bar.Window.MouseMove(_still + new Vector(-60, 0));
        bar.Click(new Vector(-60, 0));
        WindowInput.Type(bar.Window, "github");
        var filter = bar.Window.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "FilterButton");
        Assert.True(filter.IsEffectivelyVisible);
        WindowInput.Tap(bar.Window, filter);

        Assert.True(bar.Window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Popup>().Single(popup => popup.Name == "FilterPopup").IsOpen, "the filter button lost its click");
    });

    [Fact]
    public Task A_resting_hand_moves_the_pointer_a_little() => Zoomed(150, bar =>
    {
        bar.Wait(600);
        bar.Window.MouseMove(_still + new Vector(3, 2));
        bar.Click(new Vector(3, 2));
        bar.Wait(150);
        bar.Click(new Vector(3, 2));

        Assert.Equal((WindowState.Normal, false), (bar.Window.WindowState, bar.Search.IsFocused));
    });

    [Fact]
    public Task A_window_enlarged_another_way_leaves_the_search_its_click() => With(bar =>
    {
        bar.Window.MouseMove(_still);
        bar.Resize(WindowState.Maximized, Bar.Large);
        bar.Click();

        Assert.True(bar.Search.IsFocused, "a click on the search did not take it");
    });

    /// <summary>A finger is no pointer that moves away, and a touch would take the search as it lifts.</summary>
    [Fact]
    public Task A_tap_in_place_leaves_the_search_and_a_double_tap_puts_the_window_back() => Zoomed(150, bar =>
    {
        bar.Wait(600);
        bar.Tap();
        Assert.Equal((WindowState.Maximized, false), (bar.Window.WindowState, bar.Search.IsFocused));

        bar.Wait(1000);
        bar.Tap();
        bar.Wait(150);
        bar.Tap(new Vector(5, 3));
        Assert.Equal((WindowState.Normal, false), (bar.Window.WindowState, bar.Search.IsFocused));
    });

    [Fact]
    public Task A_tap_elsewhere_on_the_search_takes_it() => Zoomed(150, bar =>
    {
        bar.Wait(600);
        bar.Tap(new Vector(-60, 0));
        Assert.True(bar.Search.IsFocused);
    });

    /// <summary>The window made small puts Lock under the pointer on a Mac: the double-click's own second press isn't a click on it, and the next one is.</summary>
    [Fact]
    public Task Lock_under_the_pointer_takes_its_first_click() => With(bar =>
    {
        bar.Resize(WindowState.Normal, Bar.Small);
        var clicks = 0;
        var at = bar.Lock.TranslatePoint(new Rect(bar.Lock.Bounds.Size).Center, bar.Window)!.Value;
        bar.Lock.Click += (_, e) =>
        {
            clicks++;
            e.Handled = true;
        };
        bar.Resize(WindowState.Maximized, Bar.Large);
        bar.Wait(1000);
        bar.ClickAt(at);
        bar.Wait(150);
        bar.Resize(WindowState.Normal, Bar.Small);
        bar.ClickAt(at);
        Assert.Equal(0, clicks);

        bar.Wait(1000);
        bar.ClickAt(at);
        Assert.Equal(1, clicks);
    }, onMac: true);

    [Fact]
    public Task A_single_click_and_a_resize_from_something_else_leave_the_search_its_click() => With(bar =>
    {
        bar.Resize(WindowState.Normal, Bar.Small);
        bar.Wait(1000);
        bar.Click();
        bar.Wait(1000);
        bar.Resize(WindowState.Normal, Bar.Large);
        bar.Click();
        Assert.True(bar.Search.IsFocused, "a click on the search did not take it");
    });

    [Fact]
    public Task Another_resize_gives_the_spot_back_to_the_search() => Zoomed(150, bar =>
    {
        bar.Wait(1000);
        bar.Resize(WindowState.Normal, Bar.Large - 40);
        bar.Click();
        Assert.True(bar.Search.IsFocused, "a click on the search did not take it");
    });

    [Fact]
    public Task The_window_losing_the_keyboard_gives_the_spot_back_to_the_search() => Zoomed(150, bar =>
    {
        bar.Window.Activate();
        WindowInput.Drain();
        WindowInput.Deactivate(bar.Window);
        bar.Window.Activate();
        WindowInput.Drain();
        bar.Wait(1000);
        bar.Click();
        Assert.True(bar.Search.IsFocused, "a click on the search did not take it");
    });

    private static Task Zoomed(int between, Action<Bar> test) => With(bar =>
    {
        bar.ZoomByTheBar(between);
        test(bar);
    });

    private static Task With(Action<Bar> test, bool onMac = false) => HeadlessSession.On(() =>
    {
        var system = DrawnSystem.Current;
        DrawnSystem.Current = onMac ? DesktopSystem.MacOS : system;

        try
        {
            using var shell = new RenderedShell("keypaste-title-zoom-");
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            test(new Bar(shell));
        }
        finally
        {
            DrawnSystem.Current = system;
        }
    });

    private sealed class Bar
    {
        internal const double Small = 1100;
        internal const double Large = 1400;

        private static readonly FieldInfo _elapsed = typeof(Stopwatch).GetField("_elapsed", BindingFlags.Instance | BindingFlags.NonPublic)!;

        private readonly RenderedShell _shell;
        private readonly Stopwatch _clicks;

        // The headless window stamps its clicks from this watch; stopped, it moves only as a test says, however slow the machine.
        internal Bar(RenderedShell shell)
        {
            _shell = shell;
            var impl = shell.Window.PlatformImpl!;
            _clicks = (Stopwatch)impl.GetType().GetField("_st", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(impl)!;
            _clicks.Stop();
            Wait(10_000);
        }

        internal Window Window => _shell.Window;

        internal TextBox Search => _shell.Named<TextBox>("TitleSearch");

        internal void Wait(int milliseconds) => _elapsed.SetValue(_clicks, (long)_elapsed.GetValue(_clicks)! + (Stopwatch.Frequency / 1000 * milliseconds));

        internal Button Lock => _shell.Named<Button>("LockButton");

        internal void Click(Vector drift = default) => ClickAt(_still + drift);

        internal void ClickAt(Point at)
        {
            Window.MouseDown(at, MouseButton.Left);
            Window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }

        internal void Tap(Vector drift = default)
        {
            Window.TouchEnd(Window.TouchBegin(_still + drift), _still + drift);
            Dispatcher.UIThread.RunJobs();
        }

        internal void ZoomByTheBar(int between, WindowState large = WindowState.Maximized)
        {
            Resize(WindowState.Normal, Small);
            Wait(1000);
            Assert.False(IsOverSearch(), "the pointer starts over the search");
            Window.MouseMove(_still);
            Click();
            Wait(between);
            Resize(large, Large);
            Click();
            Assert.True(IsOverSearch(), "the zoom left the pointer off the search");
            Assert.False(Search.IsFocused, "the double-click that zoomed opened the search");
        }

        internal void Resize(WindowState state, double width)
        {
            Window.WindowState = state;
            Window.Width = width;
            WindowInput.Drain();
            DrawnFrame.AssertDrawn(Window);
        }

        private bool IsOverSearch() =>
            Search.TranslatePoint(default, Window) is { } corner && new Rect(corner, Search.Bounds.Size).Contains(_still);
    }
}
