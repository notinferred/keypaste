using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The head of an agent's card: its name, a dot, what is said of it and, at the end, its place among the cards that wait. What is said is
/// never cut: the name gives way first, and where too little of that would be left it stands on a line of its own, without the dot.
/// </summary>
internal sealed class CardHeadLine : Panel
{
    internal static readonly StyledProperty<double> SpacingProperty = StackPanel.SpacingProperty.AddOwner<CardHeadLine>();
    internal static readonly StyledProperty<double> LineHeightProperty = AvaloniaProperty.Register<CardHeadLine, double>(nameof(LineHeight));
    internal static readonly StyledProperty<double> NameLeastWidthProperty = AvaloniaProperty.Register<CardHeadLine, double>(nameof(NameLeastWidth));

    internal static readonly StyledProperty<bool> CutsNameProperty = AvaloniaProperty.Register<CardHeadLine, bool>(nameof(CutsName));

    // A name drawn at a fraction of a pixel isn't cut.
    private const double _rounding = 0.5;

    private bool _isApart;

    static CardHeadLine() => AffectsMeasure<CardHeadLine>(SpacingProperty, LineHeightProperty, NameLeastWidthProperty);

    /// <summary>The room before the place.</summary>
    internal double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The height of the name's line.</summary>
    internal double LineHeight
    {
        get => GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    /// <summary>The least a name is shortened to.</summary>
    internal double NameLeastWidth
    {
        get => GetValue(NameLeastWidthProperty);
        set => SetValue(NameLeastWidthProperty, value);
    }

    /// <summary>Whether the name is shortened, at the last layout.</summary>
    internal bool CutsName
    {
        get => GetValue(CutsNameProperty);
        set => SetValue(CutsNameProperty, value);
    }

    private (Control Name, Control Dot, Control Said, Control Place) Parts => (Children[0], Children[1], Children[2], Children[3]);

    protected override Size MeasureOverride(Size availableSize)
    {
        var (name, dot, said, place) = Parts;

        foreach (var child in Children)
        {
            child.Measure(Size.Infinity);
        }

        var line = Math.Max(0, availableSize.Width - RoomOfPlace());
        var beside = said.DesiredSize.Width > 0 ? dot.DesiredSize.Width + said.DesiredSize.Width : 0;
        _isApart = beside > 0 && Math.Min(name.DesiredSize.Width, NameLeastWidth) + beside > line;

        if (_isApart)
        {
            said.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        var room = _isApart ? line : line - beside;
        SetCurrentValue(CutsNameProperty, name.DesiredSize.Width > room + _rounding);
        name.Measure(new Size(room, LineHeight));
        var width = name.DesiredSize.Width + (_isApart ? 0 : beside) + RoomOfPlace();
        return _isApart
            ? new Size(Math.Max(width, said.DesiredSize.Width), LineHeight + said.DesiredSize.Height)
            : new Size(width, LineHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (name, dot, said, place) = Parts;
        var (nameWidth, dotWidth) = (name.DesiredSize.Width, _isApart || said.DesiredSize.Width == 0 ? 0 : dot.DesiredSize.Width);
        name.Arrange(new Rect(0, 0, nameWidth, LineHeight));
        dot.Arrange(new Rect(nameWidth, 0, dotWidth, dotWidth == 0 ? 0 : LineHeight));
        said.Arrange(_isApart ? new Rect(0, LineHeight, finalSize.Width, said.DesiredSize.Height) : new Rect(nameWidth + dotWidth, 0, said.DesiredSize.Width, LineHeight));
        place.Arrange(new Rect(finalSize.Width - place.DesiredSize.Width, 0, place.DesiredSize.Width, LineHeight));
        return finalSize;
    }

    private double RoomOfPlace() => Parts.Place.DesiredSize.Width is > 0 and var width ? width + Spacing : 0;
}
