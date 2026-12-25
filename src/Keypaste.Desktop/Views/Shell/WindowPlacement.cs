using Avalonia;
using Keypaste.Core.Settings;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>Where a window goes on the screens there are now, as it was left or for the first time.</summary>
internal static class WindowPlacement
{
    /// <summary>The smallest the window goes at <paramref name="zoom"/>: the design's minimum scaled, but never more than its screen holds, so every zoom stays open to a small screen and the body scrolls inside.</summary>
    internal static Size Minimum(double zoom, ScreenArea? screen)
    {
        var width = WindowChrome.MinimumWidth * zoom;
        var height = WindowChrome.MinimumHeight * zoom;

        return screen is { Size: var room } ? new Size(Math.Min(width, room.Width), Math.Min(height, room.Height)) : new Size(width, height);
    }

    /// <summary>Puts the window wholly inside the working area it most overlaps, or the first one when it overlaps none.</summary>
    /// <param name="saved">The window as it was left.</param>
    /// <param name="minimum">The window's minimum size, in device-independent pixels.</param>
    /// <param name="areas">The screens, the main one first; at least one.</param>
    /// <returns>Its position in screen units and its size in device-independent pixels.</returns>
    internal static (PixelPoint Position, Size Size) Fit(WindowLayout saved, Size minimum, IReadOnlyList<ScreenArea> areas)
    {
        // MaxBy keeps the first of equals, so a window on no screen goes to the main one.
        var (area, scaling) = areas.MaxBy(area => Overlap(saved, area));

        var width = Math.Min(Math.Max(saved.Width, minimum.Width), area.Width / scaling);
        var height = Math.Min(Math.Max(saved.Height, minimum.Height), area.Height / scaling);
        var spanX = (int)Math.Ceiling(width * scaling);
        var spanY = (int)Math.Ceiling(height * scaling);

        return (
            new PixelPoint(
                Math.Clamp(saved.X, area.X, Math.Max(area.X, area.Right - spanX)),
                Math.Clamp(saved.Y, area.Y, Math.Max(area.Y, area.Bottom - spanY))),
            new Size(width, height));
    }

    /// <summary>Puts a window that was never placed in the middle of <paramref name="area"/>, no larger than the area.</summary>
    /// <param name="size">The size it opens at where there is room, in device-independent pixels.</param>
    /// <param name="minimum">The window's minimum size, in device-independent pixels.</param>
    /// <param name="area">The screen it opens on.</param>
    /// <returns>Its position in screen units and its size in device-independent pixels.</returns>
    internal static (PixelPoint Position, Size Size) Centre(Size size, Size minimum, ScreenArea area)
    {
        var middle = area.WorkingArea.CenterRect(new PixelRect(PixelSize.FromSize(size, area.Scaling)));

        return Fit(new WindowLayout(middle.X, middle.Y, (int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), WindowMode.Normal, false), minimum, [area]);
    }

    /// <summary>Whether a window asked to stand at <paramref name="asked"/> does. Linux answers a move and a new size each a moment after it is asked, in whole pixels.</summary>
    internal static bool Stands((PixelPoint Position, Size Size) asked, PixelPoint position, Size size) =>
        Math.Abs(position.X - asked.Position.X) <= 1
        && Math.Abs(position.Y - asked.Position.Y) <= 1
        && Math.Abs(size.Width - asked.Size.Width) < 1
        && Math.Abs(size.Height - asked.Size.Height) < 1;

    private static long Overlap(WindowLayout saved, ScreenArea screen)
    {
        var area = screen.WorkingArea;
        var right = saved.X + (long)Math.Ceiling(saved.Width * screen.Scaling);
        var bottom = saved.Y + (long)Math.Ceiling(saved.Height * screen.Scaling);
        var across = Math.Min(right, area.Right) - Math.Max(saved.X, area.X);
        var down = Math.Min(bottom, area.Bottom) - Math.Max(saved.Y, area.Y);

        return across > 0 && down > 0 ? across * down : 0;
    }
}
