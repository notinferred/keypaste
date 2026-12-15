using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The window's backdrop under the panes: the owner's banner at <c>KpBackdropWidth</c>, placed at <c>KpBackdropAlignX</c> and
/// <c>KpBackdropAlignY</c> of the room by which it overhangs the window, as CSS's background-position places it. High contrast draws none.
/// </summary>
internal sealed class WindowBackdrop : Control
{
    private static readonly Lazy<Bitmap> _banner = new(() => new Bitmap(AssetLoader.Open(new Uri("avares://keypaste-app/Assets/backdrop.jpg"))));

    public WindowBackdrop()
    {
        IsHitTestVisible = false;
        Focusable = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }

    /// <summary>Where the banner is drawn in a room of <paramref name="room"/>, for an image of <paramref name="image"/> pixels.</summary>
    internal static Rect Placement(Size room, PixelSize image, double width, double alignX, double alignY)
    {
        var height = width * image.Height / image.Width;
        return new Rect((room.Width - width) * alignX, (room.Height - height) * alignY, width, height);
    }

    public override void Render(DrawingContext context)
    {
        if (ActualThemeVariant == HighContrast.Dark
            || this.FindResource("KpBackdropWidth") is not double width
            || this.FindResource("KpBackdropAlignX") is not double alignX
            || this.FindResource("KpBackdropAlignY") is not double alignY)
        {
            return;
        }

        var banner = _banner.Value;
        using (context.PushClip(new Rect(Bounds.Size)))
        {
            context.DrawImage(banner, new Rect(banner.Size), Placement(Bounds.Size, banner.PixelSize, width, alignX, alignY));
        }
    }
}
