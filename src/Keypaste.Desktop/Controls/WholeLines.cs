using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Holds a <see cref="ScrollViewer"/> and, when what it scrolls is taller than its room, ends it between two lines, so before it is
/// scrolled no line of text or icon is cut in half at the bottom edge. A long one is a Tab stop, so the keyboard scrolls it.
/// </summary>
internal sealed class WholeLines : Decorator
{
    // Layout rounds to the display's pixels, so a line that ends on the edge may pass it by less than one.
    private const double _rounding = 0.5;

    // How much sooner than its room the scroll viewer ends, as the last layout found.
    private double _short;

    // What scrolls can change with no change to the room this one is given.
    public WholeLines() => AddHandler(ScrollViewer.ScrollChangedEvent, (_, change) =>
    {
        if (change.ExtentDelta != default)
        {
            InvalidateArrange();
        }

        if (Child is ScrollViewer scroller && ReferenceEquals(change.Source, scroller))
        {
            scroller.Focusable = scroller.Extent.Height > scroller.Viewport.Height + _rounding;
        }
    });

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize.WithHeight(Math.Max(0, availableSize.Height - _short)));
        return size.WithHeight(size.Height + _short);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        base.ArrangeOverride(finalSize.WithHeight(Math.Max(0, finalSize.Height - _short)));

        // Where the lines are is known once they are laid out; ending higher moves none of them, so a second pass settles it.
        if (Shortfall() is var needed && Math.Abs(needed - _short) > _rounding)
        {
            _short = needed;
            InvalidateMeasure();
        }

        return finalSize;
    }

    // How much sooner than its room the scroll viewer must end to cut no line.
    private double Shortfall()
    {
        if (Child is not ScrollViewer { Presenter: ScrollContentPresenter { Child: { } content } presenter })
        {
            return 0;
        }

        var room = presenter.Bounds.Height + _short;

        if (content.Bounds.Height + content.Margin.Top + content.Margin.Bottom <= room + _rounding)
        {
            return 0;
        }

        var edge = room - content.Margin.Top;
        var whole = LastWhole(content, edge);
        return whole > 0 ? edge - whole : 0;
    }

    // The lowest edge at or above this one that crosses no line; lines side by side can overlap, so moving up for one can meet another.
    private static double LastWhole(Control content, double edge)
    {
        List<(double Top, double Bottom)> lines = [.. content.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible).SelectMany(control => Lines(control, content))];

        while (lines.Where(line => line.Top < edge && line.Bottom > edge + _rounding).Select(line => (double?)line.Top).Min() is { } top)
        {
            edge = top;
        }

        return edge;
    }

    private static IEnumerable<(double Top, double Bottom)> Lines(Control control, Control content)
    {
        if (control is not (TextBlock or KpIcon) || control.TranslatePoint(default, content) is not { } origin)
        {
            yield break;
        }

        if (control is not TextBlock text)
        {
            yield return (origin.Y, origin.Y + control.Bounds.Height);
            yield break;
        }

        var top = origin.Y + text.Padding.Top;

        foreach (var line in text.TextLayout.TextLines)
        {
            yield return (top, top + line.Height);
            top += line.Height;
        }
    }
}
