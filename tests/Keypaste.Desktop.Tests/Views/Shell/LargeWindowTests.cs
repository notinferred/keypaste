using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Navigation;
using Keypaste.Desktop.Tests.Rendering;
using Keypaste.Desktop.ViewModels.Items;
using Xunit;

namespace Keypaste.Desktop.Tests.Views.Shell;

/// <summary>
/// From a narrow window to a 4K display, the backdrop and every pane reach the window's edges, so the window's own colour never shows in a
/// band at the foot, behind the title bar or at the side, as it did once the window grew past the 1600 by 800 the banner was drawn at.
/// </summary>
[Trait("Level", "UI")]
public sealed class LargeWindowTests
{
    [Theory]
    [InlineData(860, 720)]
    [InlineData(1280, 800)]
    [InlineData(1920, 1080)]
    [InlineData(2310, 1600)]
    [InlineData(2560, 1440)]
    [InlineData(3840, 2160)]
    public Task The_backdrop_and_the_panes_reach_every_edge(int width, int height) => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-large-window-");
        shell.Window.Width = width;
        shell.Window.Height = height;
        var entries = shell.Show<EntriesViewModel>(DestinationKind.Entries);
        entries.Selected = entries.Rows[0];
        RenderedShell.Drain();
        shell.Frame();
        var window = new Rect(0, 0, width, height);

        var backdrop = shell.Named<WindowBackdrop>("Backdrop");
        Assert.Equal(window, Placed(shell, backdrop));
        var banner = WindowBackdrop.Placement(backdrop.Bounds.Size, new PixelSize(2000, 1000), 1600, 0.62, 0.4);
        Assert.True(banner.Contains(window), $"the banner at {banner} leaves part of {width} x {height} uncovered");

        // The title bar spans the window, and under it the panes reach its right edge and its foot.
        Assert.Equal(width, Placed(shell, shell.Named<Border>("TitleBar")).Right, 0.5);
        var panes = new[] { "Sidebar", "ListColumn", "ContentColumn" }.Where(name => shell.Named<Control>(name).IsEffectivelyVisible).Select(name => (name, Placed(shell, shell.Named<Control>(name)))).ToList();
        Assert.NotEmpty(panes);
        Assert.All(panes, pane => Assert.True(Math.Abs(pane.Item2.Bottom - height) < 0.5, $"{pane.name} ends at {pane.Item2.Bottom}, not the window's foot {height}"));
        Assert.Equal(width, panes.Max(pane => pane.Item2.Right), 0.5);
    });

    [Fact]
    public Task Reduce_transparency_takes_the_banner_away_and_turning_it_off_brings_it_back() => HeadlessSession.On(() =>
    {
        using var shell = new RenderedShell("keypaste-plain-ground-");
        var backdrop = shell.Named<WindowBackdrop>("Backdrop");

        shell.Window.AskForVibrancy(reduceTransparency: true);
        Assert.False(backdrop.IsVisible);

        shell.Window.AskForVibrancy(reduceTransparency: false);
        Assert.True(backdrop.IsVisible);
    });

    private static Rect Placed(RenderedShell shell, Control control) =>
        new(control.TranslatePoint(default, shell.Window)!.Value, control.Bounds.Size);
}
