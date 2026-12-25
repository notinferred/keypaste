using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Words with a separator after each, wrapped onto more lines where one has no room for them all. The child each line ends with carries the class
/// <c>line-end</c>, which the theme leaves its separator undrawn by, so no line ends in one.
/// </summary>
internal sealed class SeparatedWrapPanel : WrapPanel
{
    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);

        for (var at = 0; at < Children.Count; at++)
        {
            Children[at].Classes.Set("line-end", at == Children.Count - 1 || Children[at + 1].Bounds.Y > Children[at].Bounds.Y);
        }

        return arranged;
    }
}
