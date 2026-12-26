using Avalonia;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Theme.Controls;

/// <summary>The window controls Avalonia draws over the title bar on Linux, drawn as GNOME draws its own: 22 px circles on the control fill, 8 px apart, centred in the bar.</summary>
internal static class LinuxCaptionButtons
{
    /// <summary>The circle's size.</summary>
    internal static double Size => Token.Of<double>("KpCaptionCircleSize");

    /// <summary>The room between two circles, and after the last.</summary>
    internal static double Gap => Token.Of<double>("KpCaptionCircleGap");

    /// <summary>Each caption button as a circle, centred in the bar's height.</summary>
    /// <remarks>Applied on Linux only: Windows keeps its full-height buttons, and macOS draws its own traffic lights.</remarks>
    internal static Style Circles()
    {
        var style = new Style(selector => selector.OfType<WindowDrawnDecorations>())
        {
            Children =
            {
                new Style(CaptionSigns.Buttons)
                {
                    Setters =
                    {
                        new Setter(Layoutable.WidthProperty, Size),
                        new Setter(Layoutable.HeightProperty, Size),
                        new Setter(Layoutable.MinHeightProperty, 0d),
                        new Setter(Layoutable.MinWidthProperty, 0d),
                        new Setter(Layoutable.MarginProperty, Token.Of<Thickness>("KpCaptionCircleMargin")),
                        new Setter(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center),
                        new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(Size / 2)),
                        new Setter(TemplatedControl.BackgroundProperty, new DynamicResourceExtension("ButtonBackgroundPointerOver")),
                    },
                    Children = { CircleAtRest() },
                },
            },
        };

        foreach (var sign in CaptionSigns.Drawn("KpCaptionCircleSignSize", "KpCaptionCircleSignStroke"))
        {
            style.Children.Add(sign);
        }

        return style;
    }

    // Avalonia shows a caption button's own background only under the pointer, so the circle at rest is its presenter's.
    private static Style CircleAtRest() =>
        new(selector => selector.Nesting().Not(button => button.Class(":pointerover")).Template().OfType<ContentPresenter>())
        {
            Setters =
            {
                new Setter(ContentPresenter.BackgroundProperty, new DynamicResourceExtension("KpFillControl")),
                new Setter(ContentPresenter.CornerRadiusProperty, new CornerRadius(Size / 2)),
            },
        };
}
