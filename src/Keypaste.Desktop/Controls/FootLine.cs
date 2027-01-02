using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>Lays out a card's foot on one line: the first at its start, the last at its end, and what is between halfway between them. What is between and then the first give way where they don't all fit.</summary>
internal sealed class FootLine : Panel
{
    internal static readonly StyledProperty<double> SpacingProperty = StackPanel.SpacingProperty.AddOwner<FootLine>();

    static FootLine() => AffectsMeasure<FootLine>(SpacingProperty);

    internal double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var left = availableSize.Width;

        foreach (var child in Children.Take(1).Concat(Children.Skip(1).SkipLast(1)).Prepend(Children[^1]))
        {
            child.Measure(new Size(Math.Max(0, left), availableSize.Height));
            left -= child.DesiredSize.Width + (child.IsVisible ? Spacing : 0);
        }

        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : Children.Sum(child => child.DesiredSize.Width), Children.Max(child => child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (start, end) = (Children[0].DesiredSize.Width, finalSize.Width - Children[^1].DesiredSize.Width);
        Children[0].Arrange(new Rect(0, 0, start, finalSize.Height));
        Children[^1].Arrange(new Rect(end, 0, Children[^1].DesiredSize.Width, finalSize.Height));

        foreach (var between in Children.Skip(1).SkipLast(1))
        {
            between.Arrange(new Rect((start + end - between.DesiredSize.Width) / 2, 0, between.DesiredSize.Width, finalSize.Height));
        }

        return finalSize;
    }
}
