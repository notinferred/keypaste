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
}
