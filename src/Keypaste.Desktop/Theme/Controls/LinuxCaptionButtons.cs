using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;

namespace Keypaste.Desktop.Theme.Controls;

/// <summary>The window controls Avalonia draws over the title bar on Linux, drawn as GNOME draws its own: 22 px circles on the control fill, 8 px apart, centred in the bar.</summary>
internal static class LinuxCaptionButtons
{
    /// <summary>The circle's size.</summary>
    internal const double Size = 22;

    /// <summary>The room between two circles, and after the last.</summary>
    internal const double Gap = 8;

    /// <summary>The spacing the theme's row of buttons keeps between them, which each circle's margin makes up to <see cref="Gap"/>.</summary>
    private const double _themeSpacing = 2;

    /// <summary>Each caption button as a circle, centred in the bar's height.</summary>
    /// <remarks>Applied on Linux only: Windows keeps its full-height buttons, and macOS draws its own traffic lights.</remarks>
    internal static Style Circles() =>
        new(selector => selector.OfType<WindowDrawnDecorations>().Template().OfType<StackPanel>().Name("PART_OverlayPanel").Child().OfType<Button>())
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, Size),
                new Setter(Layoutable.HeightProperty, Size),
                new Setter(Layoutable.MinHeightProperty, 0d),
                new Setter(Layoutable.MinWidthProperty, 0d),
                new Setter(Layoutable.MarginProperty, new Thickness(0, 0, Gap - _themeSpacing, 0)),
                new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(Size / 2)),
                new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("KpFillControl")),
            },
        };
}
