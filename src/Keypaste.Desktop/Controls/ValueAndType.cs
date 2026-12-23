using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>An edited field's value, then its type chip at the end: the chip takes the width its words need, up to half the room, and the value the rest.</summary>
internal sealed class ValueAndType : Panel
{
    internal static readonly StyledProperty<double> SpacingProperty = AvaloniaProperty.Register<ValueAndType, double>(nameof(Spacing));

    static ValueAndType() => AffectsMeasure<ValueAndType>(SpacingProperty);

    /// <summary>The room between the value and the chip.</summary>
    internal double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private Control Value => Children[0];

    private Control Type => Children[1];

    private double ForType => Type.IsVisible ? Type.DesiredSize.Width + Spacing : 0;

    protected override Size MeasureOverride(Size availableSize)
    {
        Type.Measure(availableSize.WithWidth(Math.Max(0, (availableSize.Width - Spacing) / 2)));
        Value.Measure(availableSize.WithWidth(Math.Max(0, availableSize.Width - ForType)));
        return new Size(Value.DesiredSize.Width + ForType, Math.Max(Value.DesiredSize.Height, Type.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var value = Math.Max(0, finalSize.Width - ForType);
        Value.Arrange(new Rect(0, 0, value, finalSize.Height));
        Type.Arrange(new Rect(finalSize.Width - Type.DesiredSize.Width, 0, Type.DesiredSize.Width, finalSize.Height));
        return finalSize;
    }
}
