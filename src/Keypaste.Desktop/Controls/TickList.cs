using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>A list whose rows are ticked. Space ticks the row the keyboard is on, and so does a press anywhere on a row.</summary>
internal sealed class TickList : ListBox
{
    public TickList()
    {
        AddHandler(TappedEvent, OnTapped, RoutingStrategies.Bubble);
        AddHandler(KeyDownEvent, OnTickKey, RoutingStrategies.Tunnel);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual pressed && RowOf(pressed) is { } row)
        {
            row.Toggle();
        }
    }

    private void OnTickKey(object? sender, KeyEventArgs e)
    {
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.None } && e.Source is Visual focused && RowOf(focused) is { } row)
        {
            row.Toggle();
            e.Handled = true;
        }
    }

    private static ITickRow? RowOf(Visual inside) =>
        inside.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext as ITickRow is { IsHeading: false } row ? row : null;
}
