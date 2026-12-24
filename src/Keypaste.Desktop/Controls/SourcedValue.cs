using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A value and where it comes from, its last child, after the one value of the others that shows: after its dots, or under them where both don't fit. A shown value takes the whole line and what stands beside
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

    private Control Value => Children.Take(Children.Count - 1).FirstOrDefault(value => value.IsVisible) ?? Children[0];

    private Control Source => Children[^1];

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

    private void GiveWay() => GiveWay(_beside && Source.IsVisible && Value is RevealedValue { IsRevealed: true });

    // Unseen rather than gone, so a screen reader still finds it.
    private void GiveWay(bool gives)
    {
        if (gives && Source.IsHitTestVisible)
        {
            // The row or the source may be telling where the value is from, over the value now shown.
            foreach (var told in Source.GetVisualDescendants().Prepend(Source).Concat(this.GetVisualAncestors().TakeWhile(part => part is not FieldRow)).OfType<Control>().Where(ToolTip.GetIsOpen))
            {
                ToolTip.SetIsOpen(told, false);
            }
        }

        Source.Opacity = gives ? 0 : 1;
        Source.IsHitTestVisible = !gives;
    }
}
