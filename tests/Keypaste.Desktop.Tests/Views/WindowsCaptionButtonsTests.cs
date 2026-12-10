using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.Theme;
using Keypaste.Desktop.Views;
using Xunit;

namespace Keypaste.Desktop.Tests.Views;

/// <summary>
/// The caption buttons as Avalonia draws them on Windows: its Fluent template and the app's styles, laid out in a headless window.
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
        Application.Current!.Styles.Add(style);

        try
        {
            var (window, host) = Decorated(zoom, state);
            var bar = WindowChrome.TitleBarHeight * zoom;

            foreach (var name in new[] { "PART_MinimizeButton", "PART_MaximizeButton", "PART_CloseButton" })
            {
                var bounds = InHost(Part(host, name), host);
                Assert.Equal(0, bounds.Top);
                Assert.Equal(bar, bounds.Height);
            }

            var close = Part(host, "PART_CloseButton");
            Assert.Equal(_windowWidth, InHost(close, host).Right);

            var corner = host.GetVisualsAt(new Point(_windowWidth - 0.5, 0.5)).ToList();
            Assert.Contains(corner, visual => visual == close || visual.GetVisualAncestors().Contains(close));

            window.Close();
        }
        finally
        {
            Application.Current!.Styles.Remove(style);
        }
    });

    [Fact]
    public Task Without_the_windows_style_the_theme_centres_its_shorter_buttons_as_linux_keeps_them() => HeadlessSession.On(() =>
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The app applies the style on Windows.");

        var (window, host) = Decorated(1, WindowState.Maximized);
        var close = InHost(Part(host, "PART_CloseButton"), host);

        Assert.Equal(30, close.Height);
        Assert.Equal((WindowChrome.TitleBarHeight - 30) / 2, close.Top);

        window.Close();
    });

    private static (Window Window, Visual Host) Decorated(double zoom, WindowState state)
    {
        var window = new Window { Width = _windowWidth, Height = 600 };
        window.Show();

        var host = (Visual)typeof(TopLevel).GetProperty("TopLevelHost", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var update = host.GetType().GetMethod("UpdateDrawnDecorations", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var titleBar = Enum.Parse(Nullable.GetUnderlyingType(update.GetParameters()[0].ParameterType)!, "TitleBar");
        update.Invoke(host, [titleBar, state, (ControlTheme?)null]);

        var decorations = (WindowDrawnDecorations)host.GetType().GetProperty("Decorations", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(host)!;
        typeof(WindowDrawnDecorations).GetProperty("TitleBarHeightOverride", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(decorations, WindowChrome.TitleBarHeight * zoom);

        WindowInput.Drain();
        DrawnFrame.Capture(window);
        return (window, host);
    }

    private static Button Part(Visual host, string name) =>
        host.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static Rect InHost(Visual control, Visual host) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(host)!.Value);
}
