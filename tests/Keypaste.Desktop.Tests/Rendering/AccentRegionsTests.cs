using Avalonia;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

[Trait("Level", "Unit")]
public sealed class AccentRegionsTests
{
    [Fact]
    public void A_run_can_bridge_rows_and_expand_either_way_without_merging_distant_neighbours()
    {
        const int width = 80;
        const int height = 13;
        var mask = new bool[width * height];
        void Mark(int x, int y, int length) => mask.AsSpan((y * width) + x, length).Fill(true);

        Mark(12, 0, 8);
        Mark(29, 0, 8);
        Mark(47, 0, 8);
        Mark(65, 0, 7);
        Mark(0, 3, 29);
        Mark(0, 7, 8);
        Mark(72, 12, 8);

        var actual = AccentElements.Components(mask, width, height, 1);
        (PixelRect Box, int Pixels)[] expected =
        [
            (new PixelRect(0, 0, 37, 4), 45),
            (new PixelRect(47, 0, 8, 1), 8),
            (new PixelRect(0, 7, 8, 1), 8),
            (new PixelRect(72, 12, 8, 1), 8),
        ];
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(1, 10, 3, 8)]
    [InlineData(1.25, 13, 4, 13)]
    [InlineData(1.5, 15, 5, 18)]
    [InlineData(2, 20, 6, 32)]
    public void A_diagonal_at_the_join_limit_counts_every_pixel_once(double zoom, int across, int down, int minimum)
    {
        var width = minimum + across;
        var mask = new bool[width * (down + 1)];
        mask.AsSpan(0, minimum - 1).Fill(true);
        mask[^2] = true;
        var region = Assert.Single(AccentElements.Components(mask, width, down + 1, zoom));
        Assert.Equal(new PixelRect(0, 0, width - 1, down + 1), region.Box);
        Assert.Equal(minimum, region.Pixels);

        var separate = new bool[mask.Length];
        separate.AsSpan(0, minimum - 1).Fill(true);
        separate[^1] = true;
        Assert.Empty(AccentElements.Components(separate, width, down + 1, zoom));
    }
}
