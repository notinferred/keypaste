using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A value and where it comes from, after its dots, or under them where both don't fit. A shown value takes the whole line and what stands beside
/// it gives way until it is hidden, so nothing moves by the value's length.
/// </summary>
internal sealed class SourcedValue : Panel
{
    internal static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<SourcedValue, double>(nameof(Spacing));

    static SourcedValue() => AffectsMeasure<SourcedValue>(SpacingProperty);

    private bool _beside;

    internal double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private RevealedValue Value => (RevealedValue)Children[0];

    private Control Source => Children[1];

    protected override Size MeasureOverride(Size availableSize)
    {
        Value.Measure(availableSize);
        Source.Measure(availableSize);
        var (value, source) = (Value.DesiredSize, Source.DesiredSize);
        var line = source.Width > 0 ? value.Width + Spacing + source.Width : value.Width;
        _beside = line <= availableSize.Width;

        return _beside
            ? new Size(line, Math.Max(value.Height, source.Height))
            : new Size(Math.Max(value.Width, source.Width), value.Height + source.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (value, source) = (Value.DesiredSize, Source.DesiredSize);

        if (_beside)
        {
            var start = value.Width + Spacing;
            Value.Arrange(new Rect(0, 0, finalSize.Width, finalSize.Height));
            Source.Arrange(new Rect(start, 0, Math.Max(0, finalSize.Width - start), finalSize.Height));
        }
        else
        {
            Value.Arrange(new Rect(0, 0, finalSize.Width, value.Height));
            Source.Arrange(new Rect(0, value.Height, finalSize.Width, source.Height));
        }

        GiveWay();
        return finalSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RevealedValue.ShownChanged += GiveWay;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        RevealedValue.ShownChanged -= GiveWay;

        // The value hides as it leaves too, after this no longer hears of it.
        GiveWay(false);
    }

    private void GiveWay() => GiveWay(_beside && Source.IsVisible && Value.IsRevealed);

    // Unseen rather than gone, so a screen reader still finds it.
    private void GiveWay(bool gives)
    {
        Source.Opacity = gives ? 0 : 1;
        Source.IsHitTestVisible = !gives;
    }
}
