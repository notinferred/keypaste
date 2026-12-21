using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A row a click acts on as a whole, as the one-time code's row copies its code: a left click anywhere on the row, off its own buttons, runs
/// <see cref="CommandProperty"/>; a button in the row keeps its own click.
/// </summary>
internal sealed class RowClick : AvaloniaObject
{
    public static readonly AttachedProperty<ICommand?> CommandProperty =
        AvaloniaProperty.RegisterAttached<RowClick, Control, ICommand?>("Command");

    static RowClick() => CommandProperty.Changed.AddClassHandler<Control>(Listen);

    private RowClick()
    {
    }

    public static ICommand? GetCommand(Control control) => control.GetValue(CommandProperty);

    public static void SetCommand(Control control, ICommand? value) => control.SetValue(CommandProperty, value);

    private static void Listen(Control row, AvaloniaPropertyChangedEventArgs change)
    {
        row.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);

        if (change.NewValue is not null)
        {
            row.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Bubble);
        }
    }

    private static void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        // A release off the row, or on one of its buttons, is not the row's click.
        if (sender is not Control row || e.InitialPressMouseButton != MouseButton.Left || e.Handled
            || !new Rect(row.Bounds.Size).Contains(e.GetPosition(row))
            || ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { } button && row.IsVisualAncestorOf(button)))
        {
            return;
        }

        if (GetCommand(row) is { } command && command.CanExecute(null))
        {
            e.Handled = true;
            command.Execute(null);
        }
    }
}
