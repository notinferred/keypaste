using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

namespace Keypaste.Desktop.Controls;

/// <summary>A fact's name and the fact at the ends of one line, or the fact whole under its name where both don't fit.</summary>
[PseudoClasses(_tall)]
internal sealed class FactLine : Panel
{
    private const string _tall = ":tall";

    internal static readonly StyledProperty<double> SpacingProperty = StackPanel.SpacingProperty.AddOwner<FactLine>();

    /// <summary>The room around both on one line.</summary>
    internal static readonly StyledProperty<Thickness> LinePaddingProperty = AvaloniaProperty.Register<FactLine, Thickness>(nameof(LinePadding));

    /// <summary>The room around one under the other.</summary>
    internal static readonly StyledProperty<Thickness> TallPaddingProperty = AvaloniaProperty.Register<FactLine, Thickness>(nameof(TallPadding));

    /// <summary>How far the fact stands under its name.</summary>
    internal static readonly StyledProperty<double> TallSpacingProperty = AvaloniaProperty.Register<FactLine, double>(nameof(TallSpacing));

    private bool _isTall;

    static FactLine() => AffectsMeasure<FactLine>(SpacingProperty, LinePaddingProperty, TallPaddingProperty, TallSpacingProperty);

    internal double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    internal Thickness LinePadding
    {
        get => GetValue(LinePaddingProperty);
        set => SetValue(LinePaddingProperty, value);
    }

    internal Thickness TallPadding
    {
        get => GetValue(TallPaddingProperty);
        set => SetValue(TallPaddingProperty, value);
    }

    internal double TallSpacing
    {
        get => GetValue(TallSpacingProperty);
        set => SetValue(TallSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (name, fact) = (Children[0], Children[1]);
        name.Measure(Size.Infinity);
        fact.Measure(Size.Infinity);

        // Half a pixel forgives the rounding of a width that fits exactly.
        _isTall = name.DesiredSize.Width + Spacing + fact.DesiredSize.Width > availableSize.Deflate(LinePadding).Width + 0.5;
        PseudoClasses.Set(_tall, _isTall);
        var padding = _isTall ? TallPadding : LinePadding;
        var room = availableSize.Deflate(padding).WithHeight(double.PositiveInfinity);

        if (_isTall)
        {
            name.Measure(room);
            fact.Measure(room);
        }

        var (first, second) = (name.DesiredSize, fact.DesiredSize);
        return (_isTall ? new Size(Math.Max(first.Width, second.Width), first.Height + TallSpacing + second.Height) : new Size(first.Width + Spacing + second.Width, Math.Max(first.Height, second.Height))).Inflate(padding);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (first, second) = (Children[0].DesiredSize, Children[1].DesiredSize);
        var room = new Rect(finalSize).Deflate(_isTall ? TallPadding : LinePadding);

        if (_isTall)
        {
            Children[0].Arrange(new Rect(room.X, room.Y, room.Width, first.Height));
            Children[1].Arrange(new Rect(room.X, room.Y + first.Height + TallSpacing, room.Width, second.Height));
        }
        else
        {
            Children[0].Arrange(new Rect(room.X, room.Center.Y - (first.Height / 2), first.Width, first.Height));
            Children[1].Arrange(new Rect(room.Right - second.Width, room.Center.Y - (second.Height / 2), second.Width, second.Height));
        }

        return finalSize;
    }
}
