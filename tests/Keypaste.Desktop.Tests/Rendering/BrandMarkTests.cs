using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Rendering;

/// <summary>
/// The mark and the wordmark draw the brand's artwork whole: each outline parses, sits inside its file's view box, and the
/// control takes the view box's proportions, clear space included, at any size.
/// </summary>
[Trait("Level", "UI")]
public sealed class BrandMarkTests
{
    [Fact]
    public Task The_mark_is_the_one_colour_iris_in_its_square_box() => HeadlessSession.On(() =>
    {
        var mark = new BrandMark { Height = 16 };
        Show(mark, () =>
        {
            Assert.Equal(new Rect(0, 0, 64, 64), mark.ViewBox);
            Assert.Equal(new Size(16, 16), mark.DesiredSize);
            AssertInside(mark.InkGeometry, mark.ViewBox);
            // Every blade parsed: the iris spans most of its box, inside its clear space.
            Assert.InRange(mark.InkGeometry!.Bounds.Width, 44, 52);
            Assert.Null(mark.StopGeometry);
            Assert.Equal(Color.Parse("#F2F2F0"), ColorOf(mark.InkBrush));
        });
    });

    [Fact]
    public Task The_wordmark_is_ink_lettering_with_an_accent_stop() => HeadlessSession.On(() =>
    {
        var wordmark = new BrandWordmark { Height = 22 };
        Show(wordmark, () =>
        {
            var box = wordmark.ViewBox;
            // Layout rounds the width up to a whole pixel.
            Assert.Equal(22 * box.Width / box.Height, wordmark.DesiredSize.Width, 1.0);
            AssertInside(wordmark.InkGeometry, box);
            AssertInside(wordmark.StopGeometry, box);
            Assert.Equal(Color.Parse("#E6EBF3"), ColorOf(wordmark.InkBrush));
            Assert.Equal(Color.Parse("#4B93FF"), ColorOf(wordmark.StopBrush));
        });
    });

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
