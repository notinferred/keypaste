using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;

namespace Keypaste.Desktop.Theme.Controls;

/// <summary>The caption buttons Avalonia draws over the title bar on Windows, made as tall as the bar, as Windows' own are, their signs in the muted text as the title bar's other buttons.</summary>
internal static class WindowsCaptionButtons
{
    /// <summary>
    /// Avalonia's Fluent theme sizes each caption button 30 high and centres it in the title bar, which is <c>KpBarHeight</c> at every zoom, so the buttons float inside the bar and a click at the top edge or the corner of a maximized window misses Close.
    /// Without a height, each button stretches to the bar's height and starts at its top, and the row already ends at the window's right edge.
    /// </summary>
    /// <remarks>Applied on Windows only: Linux draws its buttons as circles (<see cref="LinuxCaptionButtons"/>), and macOS draws its own traffic lights.</remarks>
    internal static Style FullHeight() =>
        new(selector => selector.OfType<WindowDrawnDecorations>().Template().OfType<StackPanel>().Name("PART_OverlayPanel").Child().OfType<Button>())
        {
            Setters = { new Setter(Layoutable.HeightProperty, double.NaN) },
            Children = { MutedSigns() },
        };

    /// <summary>Each button's sign in the muted text, which Avalonia draws at full strength; one pointed at keeps Avalonia's.</summary>
    internal static Style MutedSigns() =>
        new(selector => selector.Nesting().Not(button => button.Class(":pointerover")).Descendant().OfType<Avalonia.Controls.Shapes.Path>())
        {
            Setters = { new Setter(Avalonia.Controls.Shapes.Shape.FillProperty, new DynamicResourceExtension("KpMuted")) },
        };
}
