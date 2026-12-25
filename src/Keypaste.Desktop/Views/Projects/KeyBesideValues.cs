using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;

namespace Keypaste.Desktop.Views.Projects;

/// <summary>A key and the two sides of its value: three columns, or in a narrow window the key over the two.</summary>
[PseudoClasses(":narrow")]
internal sealed class KeyBesideValues : Panel
{
    internal static readonly StyledProperty<bool> IsNarrowProperty = AvaloniaProperty.Register<KeyBesideValues, bool>(nameof(IsNarrow));

    // Of the width, what the key takes beside two values, which need more room.
    private const double _keyShare = 1 / 3.5;

    static KeyBesideValues() => AffectsMeasure<KeyBesideValues>(IsNarrowProperty);

    internal bool IsNarrow
    {
        get => GetValue(IsNarrowProperty);
        set => SetValue(IsNarrowProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsNarrowProperty)
        {
            PseudoClasses.Set(":narrow", IsNarrow);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (key, value) = Widths(availableSize.Width);
        Children[0].Measure(new Size(key, double.PositiveInfinity));
        Children[1].Measure(new Size(value, double.PositiveInfinity));
        Children[2].Measure(new Size(value, double.PositiveInfinity));
        var values = Math.Max(Children[1].DesiredSize.Height, Children[2].DesiredSize.Height);
        return new Size(availableSize.Width, IsNarrow ? Children[0].DesiredSize.Height + values : Math.Max(Children[0].DesiredSize.Height, values));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (key, value) = Widths(finalSize.Width);
        var top = IsNarrow ? Children[0].DesiredSize.Height : 0;
        var left = IsNarrow ? 0 : key;
        Children[0].Arrange(new Rect(0, 0, key, IsNarrow ? top : finalSize.Height));
        Children[1].Arrange(new Rect(left, top, value, finalSize.Height - top));
        Children[2].Arrange(new Rect(left + value, top, value, finalSize.Height - top));
        return finalSize;
    }

    private (double Key, double Value) Widths(double width) => IsNarrow ? (width, width / 2) : (width * _keyShare, width * (1 - _keyShare) / 2);
}
