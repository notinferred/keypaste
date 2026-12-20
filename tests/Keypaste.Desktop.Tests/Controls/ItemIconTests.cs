using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Core;
using Keypaste.Desktop.Controls;
using SkiaSharp;
using Xunit;

namespace Keypaste.Desktop.Tests.Controls;

/// <summary>
/// An item's icon is the one its vault stores, in its own colours, else its kind's; as the header's tile, a stored icon sits on the plain
/// control fill and the kind's icon on the accent's tint.
/// </summary>
[Trait("Level", "UI")]
public sealed class ItemIconTests
{
    private static (bool Stored, bool KindShown, bool PictureShown, Size Picture, string? Tile) Shown(ItemIcon icon)
    {
        var window = new Window { Width = 200, Height = 200, Content = icon };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var kind = icon.GetVisualDescendants().OfType<KpIcon>().Single(part => part.Name == "PART_Kind");
        var picture = icon.GetVisualDescendants().OfType<Image>().Single(part => part.Name == "PART_Picture");
        string[] fills = ["KpFillControl", "KpSel"];
        var tile = fills.FirstOrDefault(key => Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var fill)
            && icon.Background is ISolidColorBrush drawn && ((ISolidColorBrush)fill!).Color == drawn.Color);
        var shown = (icon.Classes.Contains(":stored"), kind.IsEffectivelyVisible, picture.IsEffectivelyVisible, picture.Bounds.Size, tile);

        window.Close();
        window.Content = null;
        return shown;
    }

    private static StoredIcon Icon(byte[] data) => new("00112233445566778899AABBCCDDEEFF", data);

    [Fact]
    public Task A_stored_icon_shows_in_place_of_the_kinds_on_the_plain_fill() => HeadlessSession.On(() =>
    {
        var (stored, kindShown, pictureShown, picture, tile) = Shown(new ItemIcon { Classes = { "tile" }, Icon = "globe", Stored = Icon(StoredIconPictureTests.Png(64, 64, SKColors.SeaGreen)) });

        Assert.True(stored);
        Assert.False(kindShown);
        Assert.True(pictureShown);
        Assert.Equal(new Size(20, 20), picture);
        Assert.Equal("KpFillControl", tile);
    });

    [Fact]
    public Task A_refused_stored_icon_leaves_the_kinds_on_its_tint() => HeadlessSession.On(() =>
    {
        var (stored, kindShown, pictureShown, _, tile) = Shown(new ItemIcon { Classes = { "tile" }, Icon = "globe", Stored = Icon(StoredIconPictureTests.Encoded(SKEncodedImageFormat.Jpeg)) });

        Assert.False(stored);
        Assert.True(kindShown);
        Assert.False(pictureShown);
        Assert.Equal("KpSel", tile);
    });

    /// <summary>A PNG within the caps whose image data doesn't inflate gets past every check before the decoder and still leaves the kind's icon.</summary>
    [Fact]
    public Task A_stored_icon_the_decoder_fails_on_leaves_the_kinds() => HeadlessSession.On(() =>
    {
        var (stored, kindShown, pictureShown, _, tile) = Shown(new ItemIcon { Classes = { "tile" }, Icon = "globe", Stored = Icon(StoredIconPictureTests.CorruptImageData(StoredIconPictureTests.Png(32, 32, SKColors.SeaGreen))) });

        Assert.False(stored);
        Assert.True(kindShown);
        Assert.False(pictureShown);
        Assert.Equal("KpSel", tile);
    });

    /// <summary>Rows sharing an icon, or drawing it again after scrolling back, draw the one picture decoded for that icon and size.</summary>
    [Fact]
    public Task An_icon_is_decoded_once_per_size_and_shared() => HeadlessSession.On(() =>
    {
        var icon = Icon(StoredIconPictureTests.Png(64, 64, SKColors.SeaGreen));
        var one = new ItemIcon { Icon = "globe", Stored = icon };
        var other = new ItemIcon { Icon = "globe", Stored = icon };
        var tile = new ItemIcon { Classes = { "tile" }, Icon = "globe", Stored = icon };
        Shown(one);
        Shown(other);
        Shown(tile);
        var first = one.Picture;
        Shown(one);

        Assert.NotNull(first);
        Assert.Same(first, one.Picture);
        Assert.Same(first, other.Picture);
        Assert.NotSame(first, tile.Picture);
        Assert.Equal(new PixelSize(20, 20), tile.Picture!.PixelSize);
    });

    [Fact]
    public Task A_row_draws_a_stored_icon_at_the_row_icons_size() => HeadlessSession.On(() =>
    {
        var (stored, kindShown, _, picture, _) = Shown(new ItemIcon { Icon = "globe", Stored = Icon(StoredIconPictureTests.Png(128, 128, SKColors.SeaGreen)) });

        Assert.True(stored);
        Assert.False(kindShown);
        Assert.Equal(new Size(16, 16), picture);
    });
}
