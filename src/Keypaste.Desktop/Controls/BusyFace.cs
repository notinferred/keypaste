using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A button's words at rest and the spinner and words that take their place while it works, one set hidden at a time. It is as wide as the
/// wider set from the start, so the button beside it stays under the pointer when the words change.
/// </summary>
internal sealed class BusyFace : StackPanel
{
    protected override Type StyleKeyOverride => typeof(StackPanel);

    protected override Size MeasureOverride(Size availableSize)
    {
        var shown = base.MeasureOverride(availableSize);
        var hidden = Children.Where(child => !child.IsVisible).ToList();
        return shown.WithWidth(Math.Max(shown.Width, hidden.Sum(WidthOf) + (Spacing * Math.Max(0, hidden.Count - 1))));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var shown = Children.Where(child => child.IsVisible).ToList();
        var left = (finalSize.Width - shown.Sum(child => child.DesiredSize.Width) - (Spacing * Math.Max(0, shown.Count - 1))) / 2;

        foreach (var child in shown)
        {
            child.Arrange(new Rect(left, 0, child.DesiredSize.Width, finalSize.Height));
            left += child.DesiredSize.Width + Spacing;
        }

        return finalSize;
    }

    // A hidden control is not measured.
    private double WidthOf(Control hidden)
    {
        if (hidden is not TextBlock words)
        {
            return double.IsNaN(hidden.Width) ? 0 : hidden.Width;
        }

        using var line = new TextLayout(words.Text, new Typeface(words.FontFamily, words.FontStyle, words.FontWeight, words.FontStretch), words.FontSize, null, letterSpacing: words.LetterSpacing);
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        return Math.Ceiling(line.WidthIncludingTrailingWhitespace * scale) / scale;
    }
}
