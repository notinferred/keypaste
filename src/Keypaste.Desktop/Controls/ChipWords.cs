using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A type chip's icons and words on one line. Where they don't all fit, what <see cref="GivesWayProperty"/> marks goes whole, and only then are the
/// type's own words cut.
/// </summary>
internal sealed class ChipWords : Panel
{
    /// <summary>Whether a child is left out where the line has no room for all of them.</summary>
    public static readonly AttachedProperty<bool> GivesWayProperty = AvaloniaProperty.RegisterAttached<ChipWords, Control, bool>("GivesWay");

    private bool _short;

    public static bool GetGivesWay(Control control) => control.GetValue(GivesWayProperty);

    public static void SetGivesWay(Control control, bool value) => control.SetValue(GivesWayProperty, value);

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            child.Measure(availableSize.WithWidth(double.PositiveInfinity));
        }

        _short = false;
        _short = Taken > availableSize.Width;

        if (Taken > availableSize.Width && Children.OfType<TextBlock>().FirstOrDefault() is { } type)
        {
            type.Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - (Taken - type.DesiredSize.Width))));
        }

        return new Size(Math.Min(Taken, availableSize.Width), Children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var x = 0d;

        foreach (var child in Children)
        {
            var width = WidthOf(child);
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }

        return finalSize;
    }

    private double Taken => Children.Sum(WidthOf);

    private double WidthOf(Control child) => _short && GetGivesWay(child) ? 0 : child.DesiredSize.Width;
}
