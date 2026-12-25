using Avalonia;
using Avalonia.Platform;

namespace Keypaste.Desktop.Views.Shell;

/// <summary>A screen's working area, and how many of its units make one device-independent pixel.</summary>
internal readonly record struct ScreenArea(PixelRect WorkingArea, double Scaling)
{
    // macOS measures positions and screens in points, as window sizes are.
    internal static ScreenArea Of(Screen screen) => new(screen.WorkingArea, OperatingSystem.IsMacOS() ? 1 : screen.Scaling);

    /// <summary>The working area in device-independent pixels.</summary>
    internal Size Size => new(WorkingArea.Width / Scaling, WorkingArea.Height / Scaling);

    /// <summary>What is left of it for a window whose system draws <paramref name="frame"/> around it, in device-independent pixels, since a window's position is its frame's.</summary>
    internal ScreenArea Within(Size frame) => this with
    {
        WorkingArea = WorkingArea
            .WithWidth(WorkingArea.Width - (int)Math.Ceiling(frame.Width * Scaling))
            .WithHeight(WorkingArea.Height - (int)Math.Ceiling(frame.Height * Scaling)),
    };
}
