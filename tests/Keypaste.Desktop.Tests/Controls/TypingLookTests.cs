using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Presentation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// Where typing goes, as drawn: each field style shows an accent caret and edit-line while it has the keyboard;
/// a plain field places its caret where it is clicked and selects as text fields do; and keyboard focus is DESIGN's focus ring on a button or
/// checkbox, whole and rounded, and on nothing else, which shows its own focus.
/// </summary>
[Trait("Level", "UI")]
public sealed class TypingLookTests
{
    [Theory]
    [InlineData("TextBox")]
    [InlineData("TextBox.field")]
    [InlineData("MaskedInput")]
    [InlineData("MaskedInput.field")]
    public Task A_focused_field_draws_an_accent_caret_and_the_edit_line_under_it(string field) => HeadlessSession.On(() =>
    {
        var accent = Token("KpAccent");
        using var typed = new Core.SecretBuffer();
        var input = Field(field);
        var window = Show(input);

        input.Focus(NavigationMethod.Pointer);
        if (input is TextBox box)
        {
            box.Text = "typed";
            box.CaretIndex = box.Text.Length;
        }
        else
        {
            typed.Append("typed");
            ((MaskedInput)input).Sink = new FormSecret(() => typed, edit => edit(), _ => Task.CompletedTask);
            ((MaskedInput)input).MaskedLength = typed.Length;
        }

        WindowInput.Drain();
        var frame = Pixels.Capture(window);

        var caret = input is TextBox text ? text.CaretBrush : ((MaskedInput)input).Editor!.CaretBrush;
        var caretColour = Assert.IsAssignableFrom<ISolidColorBrush>(caret).Color;
        Assert.Equal(accent, caretColour);
        Assert.True(ContrastRatio.Of(caretColour, Token("KpWindow")) >= 3, $"the caret reads at {ContrastRatio.Of(caretColour, Token("KpWindow")):0.0}:1 on the window");

        var bounds = Bounds(input, window);
        Assert.True(frame.Counts(accent, bounds.X + 2, bounds.Bottom - 2, bounds.Width - 30, 2) > (bounds.Width - 30) / 2, $"{field} draws no edit-line under it");
        Assert.True(frame.Counts(accent, bounds.X, bounds.Y + 4, bounds.Width - 30, bounds.Height - 8) >= 8, $"{field} draws no caret inside it");
    });

    /// <summary>An empty password field with the keyboard draws its caret too, at a line's height, as a person sees where typing goes.</summary>
    [Fact]
    public Task An_empty_focused_password_field_draws_its_caret() => HeadlessSession.On(() =>
    {
        var accent = Token("KpAccent");
        using var typed = new Core.SecretBuffer();
        var input = (MaskedInput)Field("MaskedInput.field");
        var window = Show(input);
        input.Sink = new FormSecret(() => typed, edit => edit(), _ => Task.CompletedTask);
        input.Focus(NavigationMethod.Pointer);
        WindowInput.Drain();
        var frame = Pixels.Capture(window);

        var bounds = Bounds(input, window);
        Assert.True(frame.Counts(accent, bounds.X, bounds.Y + 4, 6, bounds.Height - 8) >= 8, "an empty field draws no caret");
    });

    [Theory]
    [InlineData("TextBox.field")]
    [InlineData("MaskedInput.field")]
    public Task A_caret_is_one_pixel_wide(string field) => HeadlessSession.On(() =>
    {
        var input = Field(field);
        var window = Show(input);
        var bounds = Bounds(input, window);
        var middle = bounds.Y + (bounds.Height / 2);
        var rest = Pixels.Capture(window);
        input.Focus(NavigationMethod.Pointer);
        WindowInput.Drain();
        Assert.Equal(1, Pixels.Capture(window).Differs(rest, bounds.X - 2, middle, 12, 1));
    });

    [Fact]
    public Task A_field_at_rest_draws_one_hairline_and_no_ring() => HeadlessSession.On(() =>
    {
        var field = Field("MaskedInput.field");
        var window = Show(field);
        WindowInput.Drain();
        var frame = Pixels.Capture(window);

        var bounds = Bounds(field, window);
        Assert.Equal(0, frame.Counts(Token("KpAccent"), bounds.X - 4, bounds.Y - 4, bounds.Width + 8, bounds.Height + 8));
        Assert.Equal(default, Frame(field).BorderThickness);
        Assert.Equal(Application.Current!.FindResource(Application.Current!.ActualThemeVariant, "KpLineUnder"), Frame(field).BoxShadow);
    });

    [Theory]
    [InlineData("TextBox.field")]
    [InlineData("MaskedInput.field")]
    [InlineData("ComboBox.field")]
    public Task A_field_in_error_draws_the_danger_line_even_with_focus(string style) => HeadlessSession.On(() =>
    {
        var field = Field(style);
        var window = Show(field);
        field.Focus(NavigationMethod.Tab);
        field.SetValue(DataValidationErrors.HasErrorsProperty, true);
        WindowInput.Drain();
        var frame = Pixels.Capture(window);
        var bounds = Bounds(field, window);
        var danger = Token("KpDanger");
        Assert.True(frame.Counts(danger, bounds.X + 2, bounds.Bottom - 2, bounds.Width - 4, 2) > bounds.Width / 2);
        Assert.Equal(0, frame.Counts(danger, bounds.X, bounds.Y, bounds.Width, bounds.Height - 3));
        Assert.Equal(0, frame.Counts(Token("KpAccent"), bounds.X + 2, bounds.Bottom - 2, bounds.Width - 4, 2));
    });

    [Fact]
    public Task A_plain_field_puts_its_caret_where_it_is_clicked_and_selects_as_text_fields_do() => HeadlessSession.On(() =>
    {
        var box = new TextBox { Text = "alpha beta", Width = 300 };
        var window = Show(box);

        DrawnFrame.Capture(window);
        var start = box.TranslatePoint(new Point(14, box.Bounds.Height / 2), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseUp(start, MouseButton.Left);
        WindowInput.Drain();
        Assert.True(box.IsFocused);
        Assert.InRange(box.CaretIndex, 0, 2);

        Key(window, PhysicalKey.End, RawInputModifiers.None);
        Assert.Equal(box.Text.Length, box.CaretIndex);

        Key(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Key(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Key(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Key(window, PhysicalKey.ArrowLeft, RawInputModifiers.Shift);
        Assert.Equal("beta", box.SelectedText);
        Assert.True(box.CanCopy);

        Key(window, PhysicalKey.Home, RawInputModifiers.None);
        Assert.Equal(0, box.CaretIndex);
        Assert.Equal(string.Empty, box.SelectedText);
    });

    [Theory]
    [InlineData(FlowDirection.LeftToRight, 1)]
    [InlineData(FlowDirection.RightToLeft, 2)]
    public Task A_switch_keeps_the_keyboard_ring_all_around_its_track(FlowDirection direction, int scale) => HeadlessSession.On(() =>
    {
        var toggle = new ToggleSwitch { OnContent = null, OffContent = null, Margin = new Thickness(8) };
        var window = new Window { Width = 180, Height = 64, Content = toggle, FlowDirection = direction };
        window.Show();
        window.SetRenderScaling(scale);
        Assert.True(toggle.Focus(NavigationMethod.Tab));
        WindowInput.Drain();
        var track = toggle.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Track");
        AssertRing(window, track);
        window.Close();
    });

    [Theory]
    [InlineData(FlowDirection.LeftToRight, 1)]
    [InlineData(FlowDirection.RightToLeft, 2)]
    public Task A_quiet_choice_shows_the_keyboard_ring_on_all_sides(FlowDirection direction, int scale) => HeadlessSession.On(() =>
    {
        var choice = new ComboBox { Classes = { "quiet" }, ItemsSource = new[] { "One", "Two" }, SelectedIndex = 0, Margin = new Thickness(8) };
        var window = new Window { Width = 250, Height = 90, Content = choice, FlowDirection = direction };
        window.Show();
        window.SetRenderScaling(scale);
        Assert.True(choice.Focus(NavigationMethod.Tab));
        WindowInput.Drain();
        var background = choice.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "Background");
        AssertRing(window, background);
        window.Close();
    });

    [Theory]
    [InlineData(FlowDirection.LeftToRight, 1)]
    [InlineData(FlowDirection.RightToLeft, 2)]
    public Task Tab_rings_each_split_target_at_its_own_radius_without_moving_either(FlowDirection direction, int scale) => HeadlessSession.On(() =>
    {
        var start = new Button { Content = "Before" };
        var face = new Button { Classes = { "split-face" }, Content = "Generate" };
        var menu = new Button { Classes = { "split-menu" }, Content = new KpIcon { Icon = "chevron-down" } };
        Avalonia.Automation.AutomationProperties.SetName(menu, "More options");
        var line = new Border { Classes = { "split-line" } };
        var split = new Border
        {
            Classes = { "split" },
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { face, line, menu } },
        };
        var window = new Window
        {
            Width = 260,
            Height = 140,
            FlowDirection = direction,
            Content = new StackPanel { Margin = new Thickness(12), Spacing = 12, Children = { start, split } },
        };
        window.Show();
        try
        {
            window.SetRenderScaling(scale);
            Assert.True(start.Focus(NavigationMethod.Pointer));
            WindowInput.Drain();
            var targets = (face.Bounds, line.Bounds, menu.Bounds);
            foreach (var button in new[] { face, menu })
            {
                Key(window, PhysicalKey.Tab, RawInputModifiers.None);
                Assert.True(button.IsFocused);
                Assert.Equal(targets, (face.Bounds, line.Bounds, menu.Bounds));
                var ring = Assert.IsType<Border>(Assert.Single(AdornerLayer.GetAdornerLayer(button)!.Children));
                Assert.False(ring.IsHitTestVisible);
                Assert.Equal(button == face ? new CornerRadius(14, 0, 0, 14) : new CornerRadius(0, 14, 14, 0), button.CornerRadius);
                Assert.Equal(button.CornerRadius, ring.CornerRadius);
                Assert.Equal(Application.Current!.FindResource(window.ActualThemeVariant, "KpFocus"), ring.BoxShadow);
                AssertRing(window, button);
            }

            // Changing a face while it holds focus must update the live adorner.
            menu.CornerRadius = new CornerRadius(6);
            WindowInput.Drain();
            var current = Assert.IsType<Border>(Assert.Single(AdornerLayer.GetAdornerLayer(menu)!.Children));
            Assert.Equal(menu.CornerRadius, current.CornerRadius);
            Assert.Equal(targets, (face.Bounds, line.Bounds, menu.Bounds));
            List<Button> presses = [];
            face.Click += (_, _) => presses.Add(face);
            menu.Click += (_, _) => presses.Add(menu);
            WindowInput.Tap(window, face);
            WindowInput.Tap(window, menu);
            Assert.Equal([face, menu], presses);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_radio_has_a_keyboard_ring_even_when_its_dot_already_marks_the_choice(bool selected) => HeadlessSession.On(() =>
    {
        var start = new Button { Content = "Before" };
        var option = new RadioButton { Content = "Only these", IsChecked = selected, Margin = new Thickness(8) };
        var window = new Window { Width = 260, Height = 120, Content = new StackPanel { Children = { start, option } } };
        window.Show();
        try
        {
            Assert.True(start.Focus(NavigationMethod.Pointer));
            WindowInput.Drain();
            var atRest = option.Bounds;
            Key(window, PhysicalKey.Tab, RawInputModifiers.None);
            Assert.True(option.IsFocused);
            Assert.Equal(selected, option.IsChecked);
            Assert.Equal(atRest, option.Bounds);
            AssertRing(window, option);
            WindowInput.Tap(window, start);
            Assert.Empty(AdornerLayer.GetAdornerLayer(option)!.Children);
            Assert.Equal(selected, option.IsChecked);
        }
        finally
        {
            window.Close();
        }
    });

    [Theory]
    [InlineData("line-rows")]
    [InlineData("segmented")]
    public Task Focus_stays_inside_the_selected_list_row_at_both_ends(string kind) => HeadlessSession.On(() =>
    {
        var list = new ListBox { Classes = { kind }, ItemsSource = new[] { "First", "Last" }, SelectedIndex = 0 };
        var window = new Window { Width = 230, Height = 120, Content = list };
        window.Show();
        try
        {
            WindowInput.Drain();
            foreach (var index in new[] { 0, 1 })
            {
                var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
                var face = row.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
                var before = row.Bounds;
                list.SelectedIndex = index;
                Assert.True(row.Focus(NavigationMethod.Tab));
                WindowInput.Drain();
                Assert.True(row.IsSelected);
                Assert.Equal(before, row.Bounds);
                Assert.Equal(Application.Current!.FindResource(window.ActualThemeVariant, "KpFocusInset"), face.BoxShadow);
                Assert.Empty(AdornerLayer.GetAdornerLayer(row)!.Children);
                var frame = Pixels.Capture(window);
                var bounds = Bounds(face, window);
                var accent = Token("KpAccent");
                Assert.True(frame.Counts(accent, bounds.X, bounds.Y, bounds.Width, 2) > 0);
                Assert.True(frame.Counts(accent, bounds.X, bounds.Bottom - 2, bounds.Width, 2) > 0);
                Assert.Equal(0, frame.Counts(accent, bounds.X, bounds.Y - 4, bounds.Width, 4));
                Assert.Equal(0, frame.Counts(accent, bounds.X, bounds.Bottom, bounds.Width, 4));
            }
        }
        finally
        {
            window.Close();
        }
    });

    private static void AssertRing(TopLevel window, Control target)
    {
        var frame = Pixels.Capture(window);
        var face = new Rect(target.Bounds.Size).TransformToAABB(target.TransformToVisual(window)!.Value);
        var bounds = PixelRect.FromRect(face, window.RenderScaling);
        var accent = Token("KpAccent");
        var side = (int)(4 * window.RenderScaling);
        var clips = target.GetVisualAncestors().Where(control => control.ClipToBounds).Select(control => control.GetType().Name);
        Assert.True(frame.Counts(accent, bounds.X - side, bounds.Y, side, bounds.Height) > 0, $"No ring on the left of {bounds}, clipped by {string.Join(", ", clips)}");
        Assert.True(frame.Counts(accent, bounds.Right, bounds.Y, side, bounds.Height) > 0);
        Assert.True(frame.Counts(accent, bounds.X, bounds.Y - side, bounds.Width, side) > 0);
        Assert.True(frame.Counts(accent, bounds.X, bounds.Bottom, bounds.Width, side) > 0);
    }

    /// <summary>The controls focus reaches from the keyboard, and whether each draws the ring in the adorner layer or shows focus itself.</summary>
    public static TheoryData<string> Focusable() =>
        ["Button", "Button.ghost", "ToggleButton", "CheckBox", "TextBox", "MaskedInput", "RadioButton", "ToggleSwitch", "ComboBox", "Slider", "ListBoxItem", "MenuItem"];

    [Theory]
    [MemberData(nameof(Focusable))]
    public Task Keyboard_focus_rings_buttons_and_leaves_controls_with_their_own_indicator_alone(string name) => HeadlessSession.On(() =>
    {
        Control control = name switch
        {
            "Button" => new Button { Content = "Save" },
            "Button.ghost" => new Button { Content = "Cancel", Classes = { "ghost" } },
            "ToggleButton" => new ToggleButton { Content = "Pin" },
            "CheckBox" => new CheckBox { Content = "Keep" },
            "TextBox" => new TextBox(),
            "MaskedInput" => new MaskedInput(),
            "RadioButton" => new RadioButton { Content = "One" },
            "ToggleSwitch" => new ToggleSwitch(),
            "ComboBox" => new ComboBox(),
            "Slider" => new Slider(),
            "ListBoxItem" => new ListBox { ItemsSource = new[] { "a", "b" } },
            "MenuItem" => new MenuItem { Header = "Open" },
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, "no such control"),
        };
        var window = Show(control);
        var target = control is ListBox list ? list.ContainerFromIndex(0)! : control;

        target.Focus(NavigationMethod.Tab);
        WindowInput.Drain();
        Assert.True(target.IsKeyboardFocusWithin);

        var adorners = AdornerLayer.GetAdornerLayer(target)!.Children;

        if (name is "Button" or "Button.ghost" or "ToggleButton" or "CheckBox" or "RadioButton")
        {
            var ring = Assert.IsType<Border>(Assert.Single(adorners));
            Assert.False(AdornerLayer.GetIsClipEnabled(ring), "the layer cuts the ring to the control's bounds, leaving two of its sides");
            Assert.Equal(Application.Current!.FindResource(Application.Current!.ActualThemeVariant, "KpFocus"), ring.BoxShadow);
        }
        else
        {
            Assert.Empty(adorners);
        }
    });

    private static Control Field(string style) => style switch
    {
        "TextBox" => new TextBox { Width = 300 },
        "ComboBox.field" => new ComboBox { Width = 300, Classes = { "field" } },
        "TextBox.field" => new TextBox { Width = 300, Classes = { "field" } },
        "MaskedInput" => new MaskedInput { Width = 300 },
        "MaskedInput.field" => new MaskedInput { Width = 300, Classes = { "field" } },
        _ => throw new ArgumentOutOfRangeException(nameof(style), style, "no such field style"),
    };

    private static MainWindow Show(Control control)
    {
        var form = new UserControl { Content = new StackPanel { Margin = new Thickness(40), Children = { control } } };
        var window = new MainWindow { Width = 480, Height = 240 };
        window.FindControl<ContentControl>("Root")!.Content = form;
        window.Show();
        WindowInput.Drain();
        return window;
    }

    private static Border Frame(Control field) => field.GetVisualDescendants().OfType<Border>().First(border => border.Name is "Frame" or "PART_BorderElement");

    private static PixelRect Bounds(Visual control, TopLevel window) =>
        PixelRect.FromRect(new Rect(control.TranslatePoint(default, window)!.Value, control.Bounds.Size), window.RenderScaling);

    private static Color Token(string key) =>
        ((ISolidColorBrush)Application.Current!.FindResource(Application.Current!.ActualThemeVariant, key)!).Color;

    private static void Key(TopLevel window, PhysicalKey key, RawInputModifiers modifiers)
    {
        window.KeyPressQwerty(key, modifiers);
        window.KeyReleaseQwerty(key, modifiers);
        WindowInput.Drain();
    }

    /// <summary>A drawn frame's colours, to find a token's colour where a control should draw it.</summary>
    private sealed class Pixels
    {
        private readonly byte[] _bgra;
        private readonly int _stride;
        private readonly PixelSize _size;

        private Pixels(byte[] bgra, int stride, PixelSize size) => (_bgra, _stride, _size) = (bgra, stride, size);

        internal static Pixels Capture(TopLevel window)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(5);
            using var bitmap = window.CaptureRenderedFrame();
            Assert.NotNull(bitmap);
            using var copy = new WriteableBitmap(bitmap.PixelSize, bitmap.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var buffer = copy.Lock();
            bitmap.CopyPixels(buffer);
            var bytes = new byte[buffer.RowBytes * bitmap.PixelSize.Height];
            Marshal.Copy(buffer.Address, bytes, 0, bytes.Length);
            return new Pixels(bytes, buffer.RowBytes, bitmap.PixelSize);
        }

        /// <summary>How many pixels of the area another frame draws in another colour.</summary>
        internal int Differs(Pixels other, int x, int y, int width, int height) => (
            from row in Enumerable.Range(y, height)
            from column in Enumerable.Range(x, width)
            let at = (row * _stride) + (column * 4)
            where !_bgra.AsSpan(at, 3).SequenceEqual(other._bgra.AsSpan(at, 3))
            select at).Count();

        /// <summary>How many pixels of the area are within a few levels of <paramref name="colour"/>.</summary>
        internal int Counts(Color colour, int x, int y, int width, int height)
        {
            var count = 0;

            for (var row = Math.Max(0, y); row < Math.Min(_size.Height, y + height); row++)
            {
                for (var column = Math.Max(0, x); column < Math.Min(_size.Width, x + width); column++)
                {
                    var at = (row * _stride) + (column * 4);

                    if (Math.Abs(_bgra[at + 2] - colour.R) <= 40 && Math.Abs(_bgra[at + 1] - colour.G) <= 40 && Math.Abs(_bgra[at] - colour.B) <= 40)
                    {
                        count++;
                    }
                }
            }

            return count;
        }
    }
}
