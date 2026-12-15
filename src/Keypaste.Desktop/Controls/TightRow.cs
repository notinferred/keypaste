using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A row whose words marked <c>gives-way</c> hide while its columns don't fit, so its inputs stay inside it, and come back once they
/// fit; a part that loses its words keeps them in its tooltip and name, as the hover buttons do.
/// </summary>
internal sealed class TightRow : Grid
{
    // Whether the row is too narrow for its words.
    private bool _tight;

    // The width the row needed with its words, when it last gave them up.
    private double _neededWidth;

    protected override Type StyleKeyOverride => typeof(Grid);

    /// <remarks>Decided on the width the row is given, not the one it is offered while measured, which can be wider.</remarks>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        var shown = Children.Where(child => child.IsVisible).ToList();

        if (!_tight && shown.Count > 0)
        {
            var needed = shown.Max(child => child.Bounds.Right) - Math.Min(0, shown.Min(child => child.Bounds.Left));

            if (needed > finalSize.Width + 0.5)
            {
                _tight = true;
                _neededWidth = needed;
                ShowWords();
            }
        }
        else if (_tight && finalSize.Width >= _neededWidth)
        {
            _tight = false;
            ShowWords();
        }

        return arranged;
    }

    private void ShowWords()
    {
        foreach (var word in this.GetVisualDescendants().OfType<TextBlock>().Where(text => text.Classes.Contains("gives-way")))
        {
            word.IsVisible = !_tight;
        }
    }
}
