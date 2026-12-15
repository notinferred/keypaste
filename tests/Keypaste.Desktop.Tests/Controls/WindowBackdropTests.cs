using Avalonia;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>The banner sits where the design's CSS puts it: 1600 wide, at 62% and 40% of the room by which it overhangs the window.</summary>
[Trait("Level", "Unit")]
public sealed class WindowBackdropTests
{
    [Theory]
    [InlineData(1280, 800, -198.4, 0)]
    [InlineData(1600, 800, 0, 0)]
    [InlineData(1280, 1000, -198.4, 80)]
    public void The_banner_is_placed_as_the_design_places_it(double width, double height, double x, double y)
    {
        var drawn = WindowBackdrop.Placement(new Size(width, height), new PixelSize(2000, 1000), 1600, 0.62, 0.4);

        Assert.Equal(new Rect(x, y, 1600, 800), drawn, new RectComparer());
    }

    private sealed class RectComparer : IEqualityComparer<Rect>
    {
        public bool Equals(Rect a, Rect b) =>
            Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01 && Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;

        public int GetHashCode(Rect obj) => 0;
    }
}
