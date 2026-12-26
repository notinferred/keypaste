using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A list whose rows are ticked. Space ticks the row the keyboard is on, and so does a press on a row's box, or anywhere on it where the list
/// has nothing else to do with a press (<see cref="TicksOnPress"/>).
/// </summary>
internal sealed class TickList : ListBox
{
    /// <summary>What marks a row's box.</summary>
    internal const string BoxClass = "tick";

    internal static readonly StyledProperty<bool> TicksOnPressProperty =
        AvaloniaProperty.Register<TickList, bool>(nameof(TicksOnPress), defaultValue: true);

    public TickList()
    {
        AddHandler(TappedEvent, OnTapped, RoutingStrategies.Bubble);
        AddHandler(KeyDownEvent, OnTickKey, RoutingStrategies.Tunnel);
    }

    /// <summary>Whether a press anywhere on a row ticks it, and not only one on its box.</summary>
    internal bool TicksOnPress
    {
        get => GetValue(TicksOnPressProperty);
        set => SetValue(TicksOnPressProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ListBox);

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual pressed && RowOf(pressed) is { } row && (TicksOnPress || pressed.GetSelfAndVisualAncestors().OfType<Border>().Any(part => part.Classes.Contains(BoxClass))))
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
