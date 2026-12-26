using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Theme.Controls;
using Keypaste.Desktop.Views.Shell;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// The caption buttons as Avalonia draws them on Windows and Linux: its Fluent template and the app's styles, laid out in a headless window.
/// </summary>
/// <remarks>
/// The headless platform draws no decorations, so each test asks the window's host for the title bar Windows asks for, through Avalonia's internals: an Avalonia upgrade that renames them fails here rather than letting the buttons drift unseen.
/// </remarks>
[Trait("Level", "UI")]
public sealed class WindowsCaptionButtonsTests
{
    private const double _windowWidth = 1000;

    public static TheoryData<double, WindowState> ZoomsAndStates()
    {
        var data = new TheoryData<double, WindowState>();

        foreach (var zoom in new[] { 1, 1.25, 1.5, 1.75, 2 })
        {
            data.Add(zoom, WindowState.Normal);
            data.Add(zoom, WindowState.Maximized);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ZoomsAndStates))]
    public Task Each_button_fills_the_title_bar_and_the_corner_pixel_is_close(double zoom, WindowState state) => HeadlessSession.On(() =>
    {
        var style = WindowsCaptionButtons.FullHeight();
        var hostStyles = HostCaptionStyles();
        Application.Current!.Styles.Add(style);

        try
        {
            var (window, host) = Decorated(zoom, state);
            var bar = WindowChrome.TitleBarHeight * zoom;

            foreach (var name in new[] { "PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton" })
            {
                var bounds = InHost(Part(host, name), host);
                Assert.Equal(0, bounds.Top);
                AssertSign(Part(host, name), size: 12, stroke: 1.2);
                Assert.Equal(bar, bounds.Height);
            }

            // A maximized window's middle button restores it, so its sign is two windows; the controls read the window's own state.
            window.WindowState = state;
            WindowInput.Drain();
            var middle = Part(host, "PART_MaximizeButton").GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
            Assert.Equal(state == WindowState.Maximized, middle.Data!.StrokeContains(new Avalonia.Media.Pen(Avalonia.Media.Brushes.White), new Point(15.5, 12)));

            var close = Part(host, "PART_CloseButton");
            Assert.Equal(_windowWidth, InHost(close, host).Right);

            var corner = host.GetVisualsAt(new Point(_windowWidth - 0.5, 0.5)).ToList();
            Assert.Contains(corner, visual => visual == close || visual.GetVisualAncestors().Contains(close));

            window.Close();
        }
        finally
        {
            Application.Current!.Styles.Remove(style);
            Application.Current.Styles.AddRange(hostStyles);
        }
    });

    /// <summary>Linux draws its window controls as GNOME does: 22 px circles, 8 px apart and from the edge, centred in the bar.</summary>
    [Fact]
    public Task On_Linux_the_buttons_are_22_px_circles_8_apart_centred_in_the_bar() => HeadlessSession.On(() =>
    {
        var style = LinuxCaptionButtons.Circles();
        var hostStyles = HostCaptionStyles();
        Application.Current!.Styles.Add(style);

        try
        {
            var (window, host) = Decorated(1, WindowState.Normal);
            var buttons = new[] { "PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton" }.Select(name => Part(host, name)).ToList();

            foreach (var button in buttons)
            {
                var bounds = InHost(button, host);
                Assert.Equal((LinuxCaptionButtons.Size, LinuxCaptionButtons.Size), (bounds.Width, bounds.Height));
                Assert.Equal((WindowChrome.TitleBarHeight - LinuxCaptionButtons.Size) / 2, bounds.Top, 0.5);
                Assert.Equal(new CornerRadius(LinuxCaptionButtons.Size / 2), button.CornerRadius);
                AssertSign(button, size: 10, stroke: 1.8);
                var circle = button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().First();
                Assert.True(button.TryFindResource("KpFillControl", button.ActualThemeVariant, out var fill));
                Assert.Equal(((Avalonia.Media.ISolidColorBrush)fill!).Color, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(circle.Background).Color);
                Assert.Equal(new CornerRadius(LinuxCaptionButtons.Size / 2), circle.CornerRadius);
            }

            Assert.Equal(LinuxCaptionButtons.Gap, InHost(buttons[1], host).Left - InHost(buttons[0], host).Right, 0.5);
            Assert.InRange(_windowWidth - InHost(buttons[2], host).Right, 1, LinuxCaptionButtons.Gap);
            Assert.True(_windowWidth - InHost(buttons[0], host).Left <= WindowChrome.CaptionButtonsWidthFor(DesktopSystem.Linux), "the controls take more room than the title bar leaves them");
            window.Close();
        }
        finally
        {
            Application.Current!.Styles.Remove(style);
            Application.Current.Styles.AddRange(hostStyles);
        }
    });

    /// <summary>
    /// Takes out the caption style the app added for the system the tests run on, to be put back after, so each test sees only the style it
    /// names: Linux's circles are centred, and left under Windows' full-height style they shift its buttons down.
    /// </summary>
    private static List<Avalonia.Styling.IStyle> HostCaptionStyles()
    {
        var styles = Application.Current!.Styles;
        var host = styles.OfType<Avalonia.Styling.Style>().Where(style => style.Selector?.ToString().Contains(nameof(Avalonia.Controls.Chrome.WindowDrawnDecorations), StringComparison.Ordinal) == true).Cast<Avalonia.Styling.IStyle>().ToList();

        foreach (var style in host)
        {
            styles.Remove(style);
        }

        return host;
    }

    private static (Window Window, Visual Host) Decorated(double zoom, WindowState state)
    {
        var window = new Window { Width = _windowWidth, Height = 600 };
        window.Show();
        var host = DrawnDecorations.Show(window, zoom, state);
        DrawnFrame.Capture(window);
        return (window, host);
    }

    // The signs are the design's: stroked on its grid at its size, never filled, in the colour of the title bar's other buttons.
    private static void AssertSign(Button button, double size, double stroke)
    {
        var sign = button.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
        Assert.True(button.TryFindResource("KpMuted", button.ActualThemeVariant, out var muted));
        Assert.Equal(((Avalonia.Media.ISolidColorBrush)muted!).Color, ((Avalonia.Media.ISolidColorBrush)sign.Stroke!).Color);
        Assert.Null(sign.Fill);
        Assert.Equal(stroke, sign.StrokeThickness);
        var shown = InHost(sign, button);
        Assert.Equal(size, shown.Width, 0.01);
        Assert.Equal(button.Bounds.Width / 2, shown.Center.X, 0.51);
        Assert.Equal(button.Bounds.Height / 2, shown.Center.Y, 0.51);
    }

    private static Button Part(Visual host, string name) =>
        host.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static Rect InHost(Visual control, Visual host) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(host)!.Value);
}
