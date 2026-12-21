using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Media;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>The three desktop SVGs retain their own canvases, outlines, open keyholes and colours.</summary>
[Trait("Level", "UI")]
public sealed class BrandMarkTests
{
    [Fact]
    public Task The_symbol_keeps_the_keyhole_open_at_its_minimum_size() => HeadlessSession.On(() =>
    {
        var mark = new BrandMark();
        Show(mark, () =>
        {
            AssertCanvas(mark, 34, 34);
            Assert.InRange(mark.InkGeometry!.Bounds.Width, 24.8, 25);
            AssertIris(mark.InkGeometry);
            Assert.Null(mark.DotGeometry);
            Assert.IsType<NoneAutomationPeer>(ControlAutomationPeer.CreatePeerForElement(mark));
        });
    });

    [Fact]
    public Task The_combined_logo_preserves_the_eight_pixel_gap_and_the_baseline_stop() => HeadlessSession.On(() =>
    {
        var logo = new BrandLockup();
        Show(logo, () =>
        {
            AssertCanvas(logo, 133.7965, 34);
            var ink = logo.InkGeometry!;
            AssertIris(ink);
            Assert.True(ink.FillContains(new Point(29, 15)));
            for (var x = 30; x < 38; x++)
            {
                Assert.False(ink.FillContains(new Point(x, 15)));
            }

            Assert.True(ink.FillContains(new Point(38, 15)));
            AssertStop(logo, 125.5845, 23.15, 3.212);
        });
    });

    [Fact]
    public Task The_standalone_wordmark_keeps_its_own_canvas_and_square_stop() => HeadlessSession.On(() =>
    {
        var wordmark = new BrandWordmark();
        Show(wordmark, () =>
        {
            AssertCanvas(wordmark, 156.307, 41);
            AssertStop(wordmark, 146.138858, 29.153, 5.168142);
        });
    });

    private static void AssertCanvas(BrandOutline mark, double width, double height)
    {
        Assert.Equal(new Rect(0, 0, width, height), mark.ViewBox);
        Assert.Equal(width, mark.DesiredSize.Width, 1.0);
        Assert.Equal(height, mark.DesiredSize.Height);
        AssertInside(mark.InkGeometry, mark.ViewBox);
        Assert.True(mark.InkGeometry!.Bounds.Height >= 24);
        Assert.Equal(Color.Parse("#F2F2F0"), ColorOf(mark.InkBrush));
        Assert.False(mark.Focusable);
    }

    private static void AssertIris(Geometry ink)
    {
        Assert.Equal(24, ink.Bounds.Height, 0.02);
        Assert.True(ink.FillContains(new Point(8, 16)));
        Assert.True(ink.FillContains(new Point(25, 20)));
        for (var y = 17; y < 29; y++)
        {
            Assert.False(ink.FillContains(new Point(17, y)));
        }
    }

    private static void AssertStop(BrandOutline mark, double x, double baseline, double size)
    {
        AssertInside(mark.DotGeometry, mark.ViewBox);
        var stop = mark.DotGeometry!.Bounds;
        Assert.Equal(x, stop.X, 0.001);
        Assert.Equal(baseline, stop.Bottom, 0.001);
        Assert.Equal(size, stop.Width, 0.001);
        Assert.Equal(size, stop.Height, 0.001);
        Assert.Equal(Color.Parse("#4B93FF"), ColorOf(mark.DotBrush));
        var peer = ControlAutomationPeer.CreatePeerForElement(mark);
        Assert.Equal(AutomationControlType.Image, peer.GetAutomationControlType());
        Assert.Equal("keypaste", peer.GetName());
    }

    private static void Show(Control mark, Action check)
    {
        var window = new Window { Content = new StackPanel { Children = { mark } } };
        window.Show();

        try
        {
            check();
        }
        finally
        {
            window.Close();
        }
    }

    private static Color ColorOf(IBrush? brush) => Assert.IsType<ISolidColorBrush>(brush, exactMatch: false).Color;

    private static void AssertInside(Geometry? geometry, Rect box)
    {
        Assert.NotNull(geometry);
        var bounds = geometry.Bounds;
        Assert.True(bounds.Width > 0 && bounds.Height > 0, "the outline is empty");
        Assert.True(box.Inflate(0.01).Contains(bounds), $"the outline {bounds} leaves its view box {box}");
    }
}
