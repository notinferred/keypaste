using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// One line of a review: its tick, its name, what saving does and its type. The name takes the room the line has beside
/// <see cref="NameReserve"/> and the widest type of the lines it is among, and wraps past it.
/// </summary>
/// <remarks>A column sized to its name measures it as if the line had no end, so the name's own limit is set from the line's width.</remarks>
internal sealed class ReviewGrid : Grid
{
    private const int _nameColumn = 1;

    private const int _typeColumn = 3;

    internal static readonly StyledProperty<double> NameReserveProperty = AvaloniaProperty.Register<ReviewGrid, double>(nameof(NameReserve));

    // Kept on the lines' list, so every line leaves the same room and one column holds all their names.
    private static readonly AttachedProperty<double> _widestTypeProperty =
        AvaloniaProperty.RegisterAttached<ReviewGrid, Control, double>("WidestType", inherits: true);

    static ReviewGrid() => AffectsMeasure<ReviewGrid>(NameReserveProperty, _widestTypeProperty);

    /// <summary>The width a line keeps for everything but its name and its type.</summary>
    internal double NameReserve
    {
        get => GetValue(NameReserveProperty);
        set => SetValue(NameReserveProperty, value);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (double.IsFinite(constraint.Width))
        {
            var type = Children.First(child => GetColumn(child) == _typeColumn);
            type.Measure(Size.Infinity);

            if (type.DesiredSize.Width > GetValue(_widestTypeProperty))
            {
                (this.FindAncestorOfType<ItemsControl>() ?? (Control)this).SetValue(_widestTypeProperty, type.DesiredSize.Width);
            }

            var most = constraint.Width - NameReserve - GetValue(_widestTypeProperty);
            Children.OfType<TextBlock>().First(child => GetColumn(child) == _nameColumn).MaxWidth = Math.Max(ColumnDefinitions[_nameColumn].MinWidth, most);
        }

        return base.MeasureOverride(constraint);
    }
}
