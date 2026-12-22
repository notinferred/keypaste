using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Prompts;

/// <summary>
/// Where a card opens on each system, as DESIGN's platform notes draw it: under the menu bar icon on macOS, above the tray
/// at the bottom right on Windows, and under the top bar's status area at the top right on Linux.
/// </summary>
/// <remarks>
/// Only macOS can tell where keypaste's icon is (<see cref="MacStatusItem"/>). Windows gives no tray icon position through
/// Avalonia, and on Linux the icon is an AppIndicator (StatusNotifierItem) whose host, the desktop's panel, draws it and its
/// menu and tells the app nothing about where; so there the card takes the corner of the work area the tray sits in, which
/// is the system's own work area and so stays clear of the taskbar or the top bar wherever they are.
/// </remarks>
internal static class CardPlacement
{
    /// <summary>The corner of the work area a card sits in on this system.</summary>
    internal static bool AtBottom => OperatingSystem.IsWindows();

    /// <summary>
    /// Where a card's window of <paramref name="size"/>, shadow band included, sits in <paramref name="area"/>, both in pixels:
    /// its card's edge 8 px in from the right and, at the bottom, from the tray's edge; at the top its shadow band stays below
    /// the menu bar, which macOS keeps windows under; centred under <paramref name="icon"/> when one is known, kept on screen.
    /// </summary>
    internal static PixelPoint At(PixelRect area, PixelSize size, double scaling, bool atBottom, PixelRect? icon = null)
    {
        var inset = Overhang(scaling);
        var rightmost = area.Right - size.Width + inset;
        var x = icon is { } under ? Math.Clamp(under.X + (under.Width / 2) - (size.Width / 2), area.X - inset, Math.Max(area.X - inset, rightmost)) : rightmost;
        var y = atBottom ? area.Bottom - size.Height + inset : area.Y;
        return new PixelPoint(x, Math.Max(area.Y, y));
    }

    /// <summary>How far a card's window passes the edge it sits at, in pixels: its shadow band, less the gap kept between the card and the screen's edge.</summary>
    internal static int Overhang(double scaling) =>
        (int)Math.Round((Token.Of<Thickness>("KpCardShadowRoom").Left - Token.Of<double>("KpCardScreenGap")) * scaling);

    /// <summary>Moves <paramref name="window"/> to where a card opens on this system, on the screen that shows the tray.</summary>
    internal static void Place(Window window)
    {
        if (window.Screens is not { Primary: { } screen })
        {
            return;
        }

        var size = PixelSize.FromSize(window.ClientSize, screen.Scaling);
        window.Position = At(screen.WorkingArea, size, screen.Scaling, AtBottom, Icon(screen));
    }

    // The menu bar icon in pixels on macOS, else null.
    private static PixelRect? Icon(Screen screen)
    {
        if (!OperatingSystem.IsMacOS() || MacStatusItem.Frame(screen.Bounds.Height / screen.Scaling) is not { } frame)
        {
            return null;
        }

        return PixelRect.FromRect(frame, screen.Scaling);
    }
}
