using Avalonia.Controls.Chrome;
using Avalonia.Layout;
using Avalonia.Styling;

namespace Keypaste.Desktop.Theme.Controls;

/// <summary>The caption buttons Avalonia draws over the title bar on Windows, made as tall as the bar, as Windows' own are, with the design's signs.</summary>
internal static class WindowsCaptionButtons
{
    /// <summary>
    /// Avalonia's Fluent theme sizes each caption button 30 high and centres it in the title bar, which is <c>KpBarHeight</c> at every zoom, so the buttons float inside the bar and a click at the top edge or the corner of a maximized window misses Close.
    /// Without a height, each button stretches to the bar's height and starts at its top, and the row already ends at the window's right edge.
    /// </summary>
    /// <remarks>Applied on Windows only: Linux draws its buttons as circles (<see cref="LinuxCaptionButtons"/>), and macOS draws its own traffic lights.</remarks>
    internal static Style FullHeight()
    {
        var style = new Style(selector => selector.OfType<WindowDrawnDecorations>())
        {
            Children =
            {
                new Style(CaptionSigns.Buttons) { Setters = { new Setter(Layoutable.HeightProperty, double.NaN) } },
            },
        };

        foreach (var sign in CaptionSigns.Drawn("KpWindowsCaptionSignSize", "KpWindowsCaptionSignStroke"))
        {
            style.Children.Add(sign);
        }

        return style;
    }
}
