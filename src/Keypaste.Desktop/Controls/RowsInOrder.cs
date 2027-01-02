using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The rows of a long table, made only near what is in view, wherever the page around it scrolls. They stay in the order they are drawn in, which
/// Tab and a screen reader follow: the base adds a row that comes later after the others.
/// </summary>
internal sealed class RowsInOrder : VirtualizingStackPanel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        // The base can take every row down as it scrolls, apart from the one this names, and the keyboard goes with its row.
        if (ItemsControl is { } table && Children.FirstOrDefault(row => row.IsKeyboardFocusWithin) is { } focused)
        {
            KeyboardNavigation.SetTabOnceActiveElement(table, focused);
        }

        return base.MeasureOverride(availableSize);
    }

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
