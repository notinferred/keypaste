using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The window's backdrop under the panes: the owner's banner at <c>KpBackdropWidth</c>, or larger where the window is, so it always covers
/// the whole window, placed at <c>KpBackdropAlignX</c> and <c>KpBackdropAlignY</c> of the room by which it overhangs it, as CSS's
/// background-position places it.
/// </summary>
internal sealed class WindowBackdrop : Control
{
#pragma warning disable RS0030 // The app's own bundled banner, never bytes from a vault.
    private static readonly Lazy<Bitmap> _banner = new(() => new Bitmap(AssetLoader.Open(new Uri("avares://keypaste-app/Assets/backdrop.jpg"))));
#pragma warning restore RS0030

    public WindowBackdrop()
    {
        IsHitTestVisible = false;
        Focusable = false;
    }

    /// <summary>Where the banner is drawn in a room of <paramref name="room"/>, for an image of <paramref name="image"/> pixels: <paramref name="width"/> wide, or wider to cover the room.</summary>
    internal static Rect Placement(Size room, PixelSize image, double width, double alignX, double alignY)
    {
        var aspect = (double)image.Height / image.Width;
        width = Math.Max(width, Math.Max(room.Width, room.Height / aspect));
        var height = width * aspect;
        return new Rect((room.Width - width) * alignX, (room.Height - height) * alignY, width, height);
    }

    public override void Render(DrawingContext context)
    {
        if (this.FindResource("KpBackdropWidth") is not double width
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
