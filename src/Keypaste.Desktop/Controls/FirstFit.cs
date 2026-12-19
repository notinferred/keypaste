using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Shows the first of its children that fits its width whole, else its last, so a line that must keep its words, such as a card's
/// "says (not verified)" and keypaste's notes on the agent's words, gives up a part that can go, such as a name, instead of being cut.
/// </summary>
/// <remarks>
/// Every child is measured at its natural width and laid out in the panel's place; only the chosen one is drawn. A child left out keeps
/// its size and place, so choosing never moves anything, and a screen reader is told only of the child the markup leaves in its view.
/// </remarks>
internal sealed class FirstFit : Panel
{
    // The child drawn, chosen on the width the panel was last offered.
    private Control? _shown;

    protected override Size MeasureOverride(Size availableSize)
    {
        _shown = null;

        foreach (var child in Children)
        {
            child.Measure(new Size(double.PositiveInfinity, availableSize.Height));

            if (_shown is null && child.DesiredSize.Width <= availableSize.Width + 0.5)
            {
                _shown = child;
            }
        }

        _shown ??= Children.Count > 0 ? Children[^1] : null;
        return _shown is null ? default : new Size(Math.Min(_shown.DesiredSize.Width, availableSize.Width), _shown.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var child in Children)
        {
            child.Arrange(new Rect(finalSize));
            child.Opacity = ReferenceEquals(child, _shown) ? 1 : 0;
        }

        return finalSize;
    }

    /// <summary>The child drawn, read by tests.</summary>
    internal Control? Shown => _shown;
}
