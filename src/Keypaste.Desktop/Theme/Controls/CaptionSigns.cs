using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Keypaste.Desktop.Theme.Tokens;
using Path = Avalonia.Controls.Shapes.Path;

namespace Keypaste.Desktop.Theme.Controls;

/// <summary>The window controls' signs, minimize, maximize, restore and close, stroked on the icons' 24-unit grid as the design draws them, in place of the filled outlines Avalonia draws.</summary>
internal static class CaptionSigns
{
    private const double _grid = 24;
    private const string _restore = "M 6.5 8.5 h 8 q 1 0 1 1 v 8 q 0 1 -1 1 h -8 q -1 0 -1 -1 v -8 q 0 -1 1 -1 Z M 8.5 8.5 v -2 q 0 -1 1 -1 h 8 q 1 0 1 1 v 8 q 0 1 -1 1 h -2";

    private static readonly (string Button, string Sign)[] _signs =
    [
        ("PART_MinimizeButton", "M 5 12 h 14"),
        ("PART_MaximizeButton", "M 6.5 5.5 h 11 q 1 0 1 1 v 11 q 0 1 -1 1 h -11 q -1 0 -1 -1 v -11 q 0 -1 1 -1 Z"),
        ("PART_CloseButton", "M 5.5 5.5 l 13 13 M 18.5 5.5 l -13 13"),
    ];

    /// <summary>What each sign is drawn with, nested in the style of the decorations that hold the buttons.</summary>
    /// <param name="size">The token of the sign's size.</param>
    /// <param name="stroke">The token of its stroke, in grid units.</param>
    internal static IEnumerable<Style> Drawn(string size, string stroke)
    {
        yield return new Style(selector => Conditioned(Buttons(selector)).Descendant().OfType<Viewbox>())
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, Token.Of<double>(size)),
                new Setter(Visual.RenderTransformProperty, null),
            },
        };
        yield return new Style(selector => Conditioned(Buttons(selector)).Descendant().OfType<Path>())
        {
            Setters =
            {
                new Setter(Layoutable.WidthProperty, _grid),
                new Setter(Layoutable.HeightProperty, _grid),
                new Setter(Shape.StretchProperty, Stretch.None),
                new Setter(Shape.FillProperty, null),
                new Setter(Shape.StrokeProperty, new DynamicResourceExtension("CaptionButtonForeground")),
                new Setter(Shape.StrokeThicknessProperty, Token.Of<double>(stroke)),
                new Setter(Shape.StrokeLineCapProperty, PenLineCap.Round),
                new Setter(Shape.StrokeJoinProperty, PenLineJoin.Round),
            },
        };
        // At rest a sign has the muted text of the title bar's other buttons; one pointed at has Avalonia's own strength.
        yield return new Style(selector => Buttons(selector).Not(button => button.Class(":pointerover")).Descendant().OfType<Path>())
        {
            Setters = { new Setter(Shape.StrokeProperty, new DynamicResourceExtension("KpMuted")) },
        };

        foreach (var (button, sign) in _signs)
        {
            yield return Sign(selector => Buttons(selector).Name(button), sign);
        }

        yield return Sign(selector => ButtonsOf(selector.Nesting().Class(":maximized")).Name("PART_MaximizeButton"), _restore);
    }

    /// <summary>The caption buttons inside the decorations the enclosing style names.</summary>
    internal static Selector Buttons(Selector? selector) => ButtonsOf(selector.Nesting());

    private static Selector ButtonsOf(Selector decorations) =>
        decorations.Template().OfType<StackPanel>().Name("PART_OverlayPanel").Child().OfType<Button>();

    // Avalonia's template sets a sign's shape, size and fill, and only a style with a condition outranks a template, so this names a class no button has.
    private static Selector Conditioned(Selector buttons) => buttons.Not(button => button.Class("avalonia-sign"));

    private static Style Sign(Func<Selector?, Selector> button, string sign) =>
        new(selector => Conditioned(button(selector)).Descendant().OfType<Path>()) { Setters = { new Setter(Path.DataProperty, StreamGeometry.Parse(sign)) } };
}
