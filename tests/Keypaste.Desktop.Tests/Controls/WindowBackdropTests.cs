using Avalonia;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// The banner sits where the design's CSS puts it: 1600 wide, at 62% and 40% of the room by which it overhangs the window; a window it would
/// leave uncovered gets it larger, so the window's own colour never shows round it.
/// </summary>
[Trait("Level", "Unit")]
public sealed class WindowBackdropTests
{
    [Theory]
    [InlineData(1280, 800, -198.4, 0, 1600)]
    [InlineData(1600, 800, 0, 0, 1600)]
    [InlineData(1280, 1000, -446.4, 0, 2000)]
    [InlineData(2310, 1600, -551.8, 0, 3200)]
    public void The_banner_is_placed_as_the_design_places_it(double width, double height, double x, double y, double drawnWidth)
    {
        var drawn = WindowBackdrop.Placement(new Size(width, height), new PixelSize(2000, 1000), 1600, 0.62, 0.4);

        Assert.Equal(new Rect(x, y, drawnWidth, drawnWidth / 2), drawn, new RectComparer());
    }

    /// <summary>From the smallest window to a 4K display, in any shape, the banner covers every pixel of the window.</summary>
    [Theory]
    [InlineData(720, 520)]
    [InlineData(860, 720)]
    [InlineData(1280, 800)]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1440)]
    [InlineData(3840, 2160)]
    [InlineData(1100, 2000)]
    [InlineData(3840, 900)]
    public void The_banner_covers_every_window(double width, double height)
    {
        var drawn = WindowBackdrop.Placement(new Size(width, height), new PixelSize(2000, 1000), 1600, 0.62, 0.4);

        Assert.True(drawn.Contains(new Rect(0, 0, width, height)), $"{drawn} leaves part of {width} x {height} uncovered");
    }

    private sealed class RectComparer : IEqualityComparer<Rect>
    {
        public bool Equals(Rect a, Rect b) =>
            Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01 && Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;

        public int GetHashCode(Rect obj) => 0;
    }
}
