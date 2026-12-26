using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A quiet button in a column of text keeps its words in the column and its padding whole on both sides of them, in its fill, its outline and where it takes a press.</summary>
[Trait("Level", "UI")]
public sealed class WordsInLineTests
{
    [Theory]
    [InlineData("", 100)]
    [InlineData("", 200)]
    [InlineData("rtl", 100)]
    [InlineData("rtl", 200)]
    public Task All_kinds_keeps_its_words_and_its_menu_under_the_lists_title(string locale, int zoom) => HeadlessSession.On(() =>
    {
        InterfaceZoom.Set(zoom);
        var rightToLeft = locale == "rtl";
        using var pseudo = rightToLeft ? PseudoLocale.RightToLeft() : null;

        try
        {
            using var shell = new RenderedShell("keypaste-words-in-line-");
            shell.Show<EntriesViewModel>(DestinationKind.Entries);
            var button = shell.Named<Button>("KindMenu");
            var words = Face(button).Child!;

            Assert.Equal((8, 8), ButtonRoom.Around(button));
            Assert.Equal(Start(shell.Named<TextBlock>("ListTitle"), rightToLeft), Start(words, rightToLeft));

            var (menu, _) = Menus.Open(button);
            var chrome = Menus.Presenter(menu).GetVisualDescendants().OfType<Border>().First();
            Assert.InRange(Start(chrome, rightToLeft), Start(words, rightToLeft) - 1, Start(words, rightToLeft) + 1);
            menu.Hide();
            Menus.WaitOutTheExit(menu);
        }
        finally
        {
            InterfaceZoom.Set(100);
        }
    });

    [Theory]
    [InlineData(nameof(LineEdge.None), 0, 0)]
    [InlineData(nameof(LineEdge.Start), 8, 0)]
    [InlineData(nameof(LineEdge.Both), 8, 8)]
    public Task The_face_and_its_outline_reach_past_the_words_edge_by_the_buttons_padding(string at, double start, double end) => HeadlessSession.On(() =>
    {
        var button = new Button { Classes = { "ghost" }, Content = "All kinds" };
        WordsInLine.SetAt(button, Enum.Parse<LineEdge>(at));
        var window = Show(button);
        button.Focus(NavigationMethod.Tab);
        WindowInput.Drain();

        var box = new Rect(button.Bounds.Size);
        var face = new Rect(-start, 0, box.Width + start + end, box.Height);
        var outline = AdornerLayer.GetAdornerLayer(button)!.Children.OfType<Border>().Single(border => AdornerLayer.GetAdornedElement(border) == button);
        Assert.Equal(face, Face(button).Bounds);
        Assert.Equal(face, outline.Bounds);
        Assert.Equal((8, 8), ButtonRoom.Around(button));
        window.Close();
    });

    [Fact]
    public Task The_reach_follows_the_buttons_padding() => HeadlessSession.On(() =>
    {
        var button = new Button { Classes = { "ghost" }, Content = "All kinds", Padding = new Thickness(12, 0) };
        WordsInLine.SetAt(button, LineEdge.Start);
        var window = Show(button);

        Assert.Equal(-12, Face(button).Bounds.Left);
        Assert.Equal((12, 12), ButtonRoom.Around(button));
        window.Close();
    });

    [Fact]
    public Task A_busy_button_keeps_its_words_whole_and_in_line() => HeadlessSession.On(() =>
    {
        var button = new Button { Classes = { "ghost" }, Content = "YubiKey" };
        WordsInLine.SetAt(button, LineEdge.Both);
        var window = Show(button);
        var words = Face(button).Child!;
        var (width, at) = (words.Bounds.Width, Start(words, rightToLeft: false));

        button.Classes.Add("busy");
        WindowInput.Drain();
        Assert.Equal((width, at), (words.Bounds.Width, Start(words, rightToLeft: false)));
        Assert.Equal((8, 8), ButtonRoom.Around(button));
        window.Close();
    });

    [Fact]
    public Task The_room_before_the_words_lights_and_presses_the_button() => HeadlessSession.On(() =>
    {
        var pressed = 0;
        var button = new Button { Classes = { "ghost" }, Content = "All kinds" };
        button.Click += (_, _) => pressed++;
        WordsInLine.SetAt(button, LineEdge.Start);
        var window = Show(button);
        var before = button.TranslatePoint(new Point(-4, button.Bounds.Height / 2), window)!.Value;

        window.MouseMove(before);
        WindowInput.Drain();
        Assert.True(button.IsPointerOver);
        window.MouseDown(before, MouseButton.Left);
        window.MouseUp(before, MouseButton.Left);
        WindowInput.Drain();
        Assert.Equal(1, pressed);
        window.Close();
    });

    /// <summary>The rule every drawn screen is held to: a one-sided padding is found, and so is a face its scroller cuts.</summary>
    [Fact]
    public Task A_button_with_more_room_at_one_side_is_found() => HeadlessSession.On(() =>
    {
        var lopsided = new Button { Classes = { "ghost" }, Name = "Lopsided", Content = "All kinds", Padding = new Thickness(0, 0, 8, 0) };
        var cut = new Button { Classes = { "ghost" }, Name = "Cut", Content = "All kinds" };
        WordsInLine.SetAt(cut, LineEdge.Start);
        var even = new Button { Classes = { "ghost" }, Name = "Even", Content = "All kinds" };
        var window = Show(new StackPanel { Children = { lopsided, new ScrollViewer { Content = cut }, even } });

        Assert.Equal(
            ["Button Lopsided (ghost) has 0 before its content and 8 after", "Button Cut (ghost) has 0 before its content and 8 after"],
            ButtonRoom.Problems(window));
        window.Close();
    });

    private static Window Show(Control content)
    {
        var window = new Window { Width = 400, Height = 300, Content = new Border { Padding = new Thickness(40), Child = content } };
        window.Show();
        WindowInput.Drain();
        return window;
    }

    private static ContentPresenter Face(Button button) => button.GetVisualDescendants().OfType<ContentPresenter>().First(part => part.TemplatedParent == button);

    // A line of English keeps its own origin at the left in a window that reads right to left, so the edge is taken from both its ends.
    private static int Start(Visual visual, bool rightToLeft)
    {
        var (one, other) = (visual.PointToScreen(default).X, visual.PointToScreen(new Point(visual.Bounds.Width, 0)).X);
        return rightToLeft ? Math.Max(one, other) : Math.Min(one, other);
    }
}
