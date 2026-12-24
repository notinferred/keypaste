using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>The face the button draws, including Fluent's template states and the text or icon inside it.</summary>
[Trait("Level", "UI")]
public sealed class ButtonStatesTests
{
    [Theory]
    [InlineData("", "KpFillControl", "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "KpText2", "KpText2", "KpText2")]
    [InlineData("primary", "AccentButtonBackground", "AccentButtonBackgroundPointerOver", "AccentButtonBackgroundPressed", "KpOnAccent", "KpOnAccent", "KpOnAccent")]
    [InlineData("danger", "KpDangerTint", "KpDangerTintHover", "KpDangerTintPressed", "KpDanger", "KpDanger", "KpDanger")]
    [InlineData("answer danger secondary", "KpFillControl", "ButtonBackgroundPointerOver", "ButtonBackgroundPressed", "KpDanger", "KpDanger", "KpDanger")]
    [InlineData("ghost", null, "KpFillHover", "KpSel", "KpMuted", "KpInk", "KpInk")]
    [InlineData("quiet", null, "KpFillHover", "KpSel", "KpInk", "KpInk", "KpInk")]
    [InlineData("link", null, null, null, "KpAccentText", "KpInk", "KpMuted")]
    [InlineData("link danger", null, null, null, "KpDanger", "KpDanger", "KpDanger")]
    public Task The_button_changes_under_the_pointer_and_on_press_then_returns_to_rest(
        string kind, string? rest, string? hover, string? pressed, string words, string pointedWords, string pressedWords) =>
        Draw(kind, (window, button, face) =>
        {
            var clicks = 0;
            button.Click += (_, _) => clicks++;
            Assert.Equal(new CornerRadius(7), face.CornerRadius);
            Assert.Equal(kind == "quiet" ? 13 : 12.5, face.FontSize);
            Assert.Equal(kind == "primary" ? FontWeight.Medium : FontWeight.Normal, face.FontWeight);
            AssertFace(face, rest, words);
            WindowInput.Hover(window, button);
            AssertFace(face, hover, pointedWords);
            WindowInput.Press(window, button);
            AssertFace(face, pressed, pressedWords);
            Assert.Equal(0, clicks);
            WindowInput.Release(window, button);
            Assert.Equal(1, clicks);
            WindowInput.Leave(window);
            AssertFace(face, rest, words);
        });

    [Theory]
    [InlineData("")]
    [InlineData("primary")]
    [InlineData("danger")]
    [InlineData("answer danger secondary")]
    [InlineData("ghost")]
    [InlineData("quiet")]
    [InlineData("link")]
    [InlineData("link danger")]
    [InlineData("icon ghost xs")]
    [InlineData("capsule more")]
    public Task Disabling_draws_a_line_inside_the_same_bounds_and_blocks_activation(string kind) =>
        Draw(kind, (window, button, face) =>
        {
            var bounds = button.Bounds;
            var clicks = 0;
            button.Click += (_, _) => clicks++;
            WindowInput.Hover(window, button);
            button.IsEnabled = false;
            WindowInput.Drain();
            Assert.Equal(bounds, button.Bounds);
            AssertFace(face, null, "KpDim");
            Assert.Equal(1, face.BoxShadow.Count);
            Assert.True(face.BoxShadow[0] is { IsInset: true, Spread: 1, Blur: 0, OffsetX: 0, OffsetY: 0 });
            Assert.Equal(ColorOf("KpLine"), face.BoxShadow[0].Color);
            Assert.False(button.Focus(NavigationMethod.Tab));
            WindowInput.Tap(window, button);
            Assert.Equal(0, clicks);

            button.IsEnabled = true;
            WindowInput.Drain();
            Assert.Equal(bounds, button.Bounds);
            Assert.Equal(0, face.BoxShadow.Count);
            Assert.True(button.Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            var ring = Assert.IsType<Border>(Assert.Single(AdornerLayer.GetAdornerLayer(button)!.Children));
            Assert.False(AdornerLayer.GetIsClipEnabled(ring));
            Assert.False(ring.IsHitTestVisible);
            Assert.Equal(face.CornerRadius, ring.CornerRadius);
            Assert.Equal(Application.Current!.FindResource(Application.Current!.ActualThemeVariant, "KpFocus"), ring.BoxShadow);
        });

    /// <summary>Add field's words fill its whole width, so a line round it would touch them.</summary>
    [Fact]
    public Task Add_field_only_dims_while_it_is_off() =>
        Draw("field-add", (_, button, face) =>
        {
            AssertFace(face, null, "KpMuted");
            button.IsEnabled = false;
            WindowInput.Drain();
            AssertFace(face, null, "KpDim");
            Assert.Equal(0, face.BoxShadow.Count);
        });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task A_dark_gap_separates_the_primary_button_from_its_focus_ring(int scale) =>
        Draw("primary", (window, button, _) =>
        {
            var surface = ColorOf("KpSurface");
            var accent = ColorOf("KpAccent");
            var gap = ColorOf("KpWindow");
            // A transparent gap would show the surface beneath the ring.
            window.Background = new SolidColorBrush(surface);
            window.SetRenderScaling(scale);
            WindowInput.Drain();
            var bounds = button.Bounds;
            Assert.True(button.Focus(NavigationMethod.Tab));
            WindowInput.Drain();
            Assert.Equal(bounds, button.Bounds);

            AvaloniaHeadlessPlatform.ForceRenderTimerTick(5);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var origin = button.TranslatePoint(default, window)!.Value;
            var edge = PixelRect.FromRect(new Rect(origin, bounds.Size), window.RenderScaling);
            var expected = new[] { surface, accent, accent, gap, gap, ColorOf("AccentButtonBackground") };
            var left = FramePixels.Read(frame, pixels =>
            {
                var row = pixels.Row(edge.Y + (edge.Height / 2));
                var colours = new Color[expected.Length * scale];
                for (var i = 0; i < colours.Length; i++)
                {
                    var at = (edge.X - (5 * scale) + i) * 4;
                    colours[i] = Color.FromRgb(row[at + 2], row[at + 1], row[at]);
                }

                return colours;
            });
            Assert.Equal(expected.SelectMany(colour => Enumerable.Repeat(colour, scale)), left);
        });

    [Fact]
    public Task A_disabled_checked_toggle_keeps_its_choice_and_shows_the_disabled_face() => HeadlessSession.On(() =>
    {
        var toggle = new ToggleButton { Classes = { "primary" }, IsChecked = true, Content = "Add" };
        Show(toggle, window =>
        {
            var face = Face(toggle);
            AssertFace(face, "AccentButtonBackground", "KpOnAccent");
            var bounds = toggle.Bounds;
            toggle.IsEnabled = false;
            WindowInput.Drain();
            AssertFace(face, null, "KpDim");
            Assert.Equal(1, face.BoxShadow.Count);
            Assert.Equal(ColorOf("KpLine"), face.BoxShadow[0].Color);
            Assert.Equal(bounds, toggle.Bounds);
            WindowInput.Tap(window, toggle);
            Assert.True(toggle.IsChecked);
        });
    });

    [Theory]
    [InlineData("", "KpFillControl", "KpText2")]
    [InlineData("primary", "AccentButtonBackground", "KpOnAccent")]
    [InlineData("danger", "KpDangerTint", "KpDanger")]
    [InlineData("link", null, "KpAccentText")]
    [InlineData("ghost", null, "KpMuted")]
    public Task A_busy_button_keeps_its_appearance_and_takes_no_press(string kind, string? fill, string words) =>
        Draw(kind, (window, button, face) =>
        {
            AssertFace(face, fill, words);
            button.Classes.Add("busy");
            button.IsEnabled = false;
            WindowInput.Drain();
            Assert.False(button.IsHitTestVisible);
            AssertFace(face, fill, words);
            Assert.Equal(0, face.BoxShadow.Count);

            button.Classes.Remove("busy");
            WindowInput.Drain();
            Assert.True(button.IsHitTestVisible);
            AssertFace(face, null, "KpDim");
            Assert.Equal(1, face.BoxShadow.Count);
        });

    [Theory]
    [InlineData("", 30, 12)]
    [InlineData("sm", 28, 10)]
    [InlineData("lg", 34, 16)]
    [InlineData("answer", 32, 12)]
    [InlineData("ghost", 30, 8)]
    [InlineData("quiet", 28, 0)]
    [InlineData("link", 20, 0)]
    [InlineData("link sm", 20, 0)]
    [InlineData("link label", 20, 0)]
    public Task A_word_button_keeps_its_target_and_side_padding(string kind, int height, int padding) =>
        Draw(kind, (_, button, _) =>
        {
            Assert.Equal(height, button.Bounds.Height);
            Assert.Equal(padding, button.Padding.Left);
            Assert.Equal(padding, button.Padding.Right);
        });

    [Theory]
    [InlineData("icon ghost", 30, 30, 16)]
    [InlineData("icon ghost sm", 28, 28, 16)]
    [InlineData("icon ghost xs", 24, 24, 14)]
    [InlineData("capsule icon", 32, 30, 16)]
    [InlineData("capsule more", 32, 30, 16)]
    public Task A_bare_icon_has_its_own_target_and_follows_the_buttons_ink(string kind, int width, int height, int size) =>
        Draw(kind, (window, button, face) =>
        {
            var icon = Assert.IsType<KpIcon>(button.Content);
            Assert.Equal(new Size(width, height), button.Bounds.Size);
            Assert.Equal(size, icon.Size);
            Assert.Equal(new Thickness(0), button.Padding);
            AssertFace(face, null, "KpMuted");
            Assert.Equal(ColorOf("KpMuted"), ColorOf(icon.Foreground));
            WindowInput.Hover(window, button);
            AssertFace(face, "KpFillHover", "KpInk");
            Assert.Equal(ColorOf("KpInk"), ColorOf(icon.Foreground));
            WindowInput.Press(window, button);
            AssertFace(face, "KpSel", "KpInk");
            WindowInput.Release(window, button);
        });

    [Theory]
    [InlineData("")]
    [InlineData("warn")]
    [InlineData("danger")]
    public Task A_strips_words_keep_their_tone_without_recolouring_its_actions(string tone) => HeadlessSession.On(() =>
    {
        var review = new Button { Classes = { "link" }, Content = "Review" };
        var end = new Button { Classes = { "link", "danger" }, Content = "End" };
        var words = new TextBlock { Text = "Access" };
        var links = new StackPanel { Classes = { "strip-links" }, Children = { review, end } };
        Grid.SetColumn(links, 1);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { words, links } };
        var strip = new Border { Classes = { "strip" }, Child = row };
        if (tone.Length > 0)
        {
            strip.Classes.Add(tone);
        }

        Show(strip, window =>
        {
            Assert.Equal(ColorOf(tone switch { "danger" => "KpDanger", "warn" => "KpWarn", _ => "KpText2" }), ColorOf(words.Foreground));
            Assert.Equal(ColorOf("KpAccentText"), ColorOf(Label(review).Foreground));
            Assert.Equal(ColorOf("KpDanger"), ColorOf(Label(end).Foreground));
            WindowInput.Hover(window, review);
            Assert.Equal(ColorOf("KpInk"), ColorOf(Label(review).Foreground));
            WindowInput.Press(window, end);
            Assert.Equal(ColorOf("KpDanger"), ColorOf(Label(end).Foreground));
            WindowInput.Release(window, end);
        });
    });

    private static Task Draw(string kind, Action<Window, Button, ContentPresenter> check) => HeadlessSession.On(() =>
    {
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        button.Classes.AddRange(kind.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        button.Content = button.Classes.Contains("icon") || button.Classes.Contains("more") ? new KpIcon { Icon = "star" } : "Review";
        Show(button, window => check(window, button, Face(button)));
    });

    private static void Show(Control control, Action<Window> check)
    {
        var window = new Window { Width = 300, Height = 100, Content = control };
        try
        {
            window.Show();
            WindowInput.Drain();
            check(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static TextBlock Label(Button button) => button.GetVisualDescendants().OfType<TextBlock>().Single();

    internal static ContentPresenter Face(Button button) =>
        button.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");

    internal static void AssertFace(ContentPresenter face, string? fill, string words)
    {
        Assert.Equal(fill is null ? Colors.Transparent : ColorOf(fill), ColorOf(face.Background));
        Assert.Equal(ColorOf(words), ColorOf(face.Foreground));
    }

    private static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static Color ColorOf(string key) =>
        ColorOf((IBrush?)Application.Current!.FindResource(Application.Current!.ActualThemeVariant, key));
}
