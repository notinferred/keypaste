using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The rows of a long table, made only near what is in view, wherever the page around it scrolls. They stay in the order they are drawn in, which
/// Tab and a screen reader follow: the base adds a row that comes later after the others.
/// </summary>
internal sealed class RowsInOrder : VirtualizingStackPanel
{
    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        var inOrder = Children.OrderBy(row => IndexFromContainer(row) is var index and >= 0 ? index : int.MaxValue).ToList();

        for (var at = 0; at < inOrder.Count; at++)
        {
            if (!ReferenceEquals(Children[at], inOrder[at]))
            {
                Children.Move(Children.IndexOf(inOrder[at]), at);
            }
        }

        return arranged;
    }
}
