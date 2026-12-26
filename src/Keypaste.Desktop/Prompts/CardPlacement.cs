using Avalonia;
using Avalonia.Platform;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Theme.Tokens;
using Keypaste.Desktop.Views.Cards;
using Keypaste.Desktop.Views.Shell;

namespace Keypaste.Desktop.Prompts;

/// <summary>
/// Where a card opens on each system: under the menu bar icon on macOS, at the top right on Windows, clear of the system's
/// own notices at the bottom right, and under the top bar's status area at the top right on Linux.
/// </summary>
/// <remarks>
/// Only macOS can tell where keypaste's icon is (<see cref="MacStatusItem"/>). Windows gives no tray icon position through
/// Avalonia, and on Linux the icon is an AppIndicator (StatusNotifierItem) whose host, the desktop's panel, draws it and its
/// menu and tells the app nothing about where; so there the card takes the top right corner of the system's own work area,
/// which stays clear of the taskbar or the top bar wherever they are.
/// </remarks>
internal static class CardPlacement
{
    /// <summary>How far a card's edge stays from the edges of the work area it opens at on this system.</summary>
    internal static Thickness Gap => Token.Of<Thickness>(
        OperatingSystem.IsMacOS() ? "KpCardGapMac" : OperatingSystem.IsWindows() ? "KpCardGapWindows" : "KpCardGapLinux");

    /// <summary>
    /// Where a card's window goes, in the screen's units, so its card sits <paramref name="gap"/> in from the edges it opens at and none of
    /// it leaves the work area, wherever the taskbar is; centred under <paramref name="icon"/> when one is there.
    /// </summary>
    /// <param name="screen">The screen's work area.</param>
    /// <param name="window">The window's size, shadow band included, in device-independent pixels.</param>
    /// <param name="band">The shadow band around the card as it is drawn, which may pass the work area's edges.</param>
    /// <param name="gap">The gap to keep, as <see cref="Gap"/> gives it.</param>
    /// <param name="icon">keypaste's icon, in the screen's units, or null.</param>
    internal static PixelPoint At(ScreenArea screen, Size window, Thickness band, Thickness gap, PixelRect? icon = null)
    {
        var area = screen.WorkingArea;
        var size = PixelSize.FromSize(window, screen.Scaling);
        int Units(double length) => (int)Math.Round(length * screen.Scaling);

        var leftmost = area.X + Units(gap.Right - band.Left);
        var rightmost = Math.Max(leftmost, area.Right - size.Width + Units(band.Right - gap.Right));
        var x = icon is { } under ? Math.Clamp(under.X + (under.Width / 2) - (size.Width / 2), leftmost, rightmost) : rightmost;
        var y = area.Y + Math.Max(0, Units(gap.Top - band.Top));
        return new PixelPoint(x, y);
    }

    /// <summary>Moves <paramref name="window"/> to where a card opens on this system, on the screen that shows the tray.</summary>
    internal static void Place(PromptWindow window)
    {
        if (window.Screens is { Primary: { } screen })
        {
            var area = ScreenArea.Of(screen);
            window.Position = At(area, window.ClientSize, window.ShadowBand, Gap, Icon(screen, area.Scaling));
        }
    }

    /// <summary>Moves a notice to where a card opens, or clear of <paramref name="card"/> while one is there.</summary>
    internal static void Place(PromptWindow notice, PromptWindow? card)
    {
        Place(notice);

        if (card is not { IsVisible: true } || notice.Screens is not { Primary: { } screen })
        {
            return;
        }

        var area = ScreenArea.Of(screen);
        notice.Position = ClearOf(
            area.WorkingArea,
            Drawn(notice.Position, notice, area.Scaling),
            Drawn(card.Position, card, area.Scaling),
            (int)Math.Round(Gap.Top * area.Scaling)) - Corner(notice, area.Scaling);
    }

    /// <summary>Where a notice goes beside a card, both as drawn without their shadows: under the card, or at its left where that leaves the work area.</summary>
    /// <param name="area">The work area.</param>
    /// <param name="notice">The notice where it would open.</param>
    /// <param name="card">The card.</param>
    /// <param name="gap">The room between them.</param>
    internal static PixelPoint ClearOf(PixelRect area, PixelRect notice, PixelRect card, int gap)
    {
        if (!notice.Intersects(card))
        {
            return notice.Position;
        }

        var y = card.Bottom + gap;
        return y + notice.Height <= area.Bottom ? new PixelPoint(notice.X, y) : new PixelPoint(card.X - gap - notice.Width, notice.Y);
    }

    private static PixelPoint Corner(PromptWindow window, double scaling) =>
        new((int)Math.Round(window.ShadowBand.Left * scaling), (int)Math.Round(window.ShadowBand.Top * scaling));

    private static PixelRect Drawn(PixelPoint position, PromptWindow window, double scaling) =>
        new(position + Corner(window, scaling), PixelSize.FromSize(window.ClientSize.Deflate(window.ShadowBand), scaling));

    /// <summary>
    /// Whether an icon is in the menu bar of the screen a card opens on. macOS says it is in the screen's bottom left corner until it has placed
    /// it, about a second after the app starts, and beside the screen when the bar has no room for it.
    /// </summary>
    /// <param name="icon">The icon's frame.</param>
    /// <param name="screen">The whole screen.</param>
    /// <param name="work">Its work area, which starts under the menu bar.</param>
    internal static bool IsInMenuBar(PixelRect icon, PixelRect screen, PixelRect work) =>
        icon.X >= screen.X && icon.Right <= screen.Right && icon.Y >= screen.Y && icon.Center.Y < work.Y;

    // The menu bar icon in the screen's units on macOS, else null.
    private static PixelRect? Icon(Screen screen, double scaling) =>
        MacStatusItem.Frame(screen.Bounds.Height / scaling) is { } frame && PixelRect.FromRect(frame, scaling) is var icon && IsInMenuBar(icon, screen.Bounds, screen.WorkingArea) ? icon : null;
}
