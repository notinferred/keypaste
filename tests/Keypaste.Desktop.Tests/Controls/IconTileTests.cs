using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Controls;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>An item's icon is its kind's: on the accent's tint as the header's tile, and with no tile in a list row.</summary>
[Trait("Level", "UI")]
public sealed class IconTileTests
{
    [Theory]
    [InlineData(null, 36, 18)]
    [InlineData("finding", 30, 18)]
    [InlineData("row-kind", 16, 16)]
    public Task A_tile_draws_the_kinds_icon_alone_at_its_size(string? style, double tile, double icon) => HeadlessSession.On(() =>
    {
        var shown = new IconTile { Icon = "globe" };

        if (style is not null)
        {
            shown.Classes.Add(style);
        }

        var window = new Window { Width = 200, Height = 200, Content = new Panel { Children = { shown }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var kind = Assert.Single(shown.GetVisualDescendants().OfType<KpIcon>());
            Assert.Equal("globe", kind.Icon);
            Assert.True(kind.IsEffectivelyVisible);
            Assert.Equal(new Size(icon, icon), kind.Bounds.Size);
            Assert.Equal(new Size(tile, tile), shown.Bounds.Size);
            Assert.Empty(shown.GetVisualDescendants().OfType<Image>());

            Assert.True(window.TryFindResource("KpSel", window.ActualThemeVariant, out var tint));
            Assert.Equal(style == "row-kind" ? null : ((ISolidColorBrush)tint!).Color, (shown.Background as ISolidColorBrush)?.Color);
        }
        finally
        {
            window.Close();
        }
    });
}
