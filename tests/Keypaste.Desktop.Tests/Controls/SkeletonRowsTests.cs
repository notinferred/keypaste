using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Keypaste.Desktop.Tests.Rendering;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>A list being read shows rows as tall as its own, each a tile and a bar in place of an icon and a name.</summary>
[Trait("Level", "UI")]
public sealed class SkeletonRowsTests
{
    [Fact]
    public Task Each_row_is_a_tile_and_a_bar_where_an_icon_and_a_name_will_be() => HeadlessSession.On(() =>
    {
        var rows = new SkeletonRows { Rows = 14 };
        var window = new Window { Width = 400, Height = 600, Content = rows };
        window.Show();
        DrawnFrame.AssertDrawn(window);

        var bars = rows.GetVisualDescendants().OfType<Border>().Select(bar => (At: new Rect(bar.TranslatePoint(default, window)!.Value, bar.Bounds.Size), bar.CornerRadius)).ToList();
        Assert.Equal(28, bars.Count);
        Assert.All(bars, bar => Assert.Equal(new CornerRadius(4), bar.CornerRadius));
        Assert.Equal([new Rect(18, 8, 14, 14), new Rect(44, 10, 110, 10), new Rect(18, 38, 14, 14), new Rect(44, 40, 140, 10)], bars.Take(4).Select(bar => bar.At));
        // The names' lengths start again after the twelfth.
        Assert.Equal((60, 110), (bars[23].At.Width, bars[25].At.Width));
        window.Close();
    });
}
