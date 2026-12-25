using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>Lays out two children at the ends of one line, or the second on a line of its own, still at its end, where both don't fit.</summary>
internal sealed class TwoEnds : Panel
{
    internal static readonly StyledProperty<double> SpacingProperty = StackPanel.SpacingProperty.AddOwner<TwoEnds>();

    static TwoEnds() => AffectsMeasure<TwoEnds>(SpacingProperty);

    internal double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        var (first, second) = (Children[0].DesiredSize, Children[1].DesiredSize);
        return Fits(availableSize.Width)
            ? new Size(first.Width + Spacing + second.Width, Math.Max(first.Height, second.Height))
            : new Size(Math.Max(first.Width, second.Width), first.Height + Spacing + second.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (first, second) = (Children[0].DesiredSize, Children[1].DesiredSize);
        var end = Math.Max(0, finalSize.Width - second.Width);

        if (Fits(finalSize.Width))
        {
            Children[0].Arrange(new Rect(0, 0, first.Width, finalSize.Height));
            Children[1].Arrange(new Rect(end, 0, second.Width, finalSize.Height));
        }
        else
        {
            Children[0].Arrange(new Rect(0, 0, first.Width, first.Height));
            Children[1].Arrange(new Rect(end, first.Height + Spacing, second.Width, second.Height));
        }

        return finalSize;
    }

    // Half a pixel forgives the rounding of a width that fits exactly.
    private bool Fits(double width) => Children[0].DesiredSize.Width + Spacing + Children[1].DesiredSize.Width <= width + 0.5;
}
