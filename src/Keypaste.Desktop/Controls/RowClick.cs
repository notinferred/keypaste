using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A row a click acts on as a whole, as the one-time code's row copies its code: a left click anywhere on the row, off its own buttons, runs
/// <see cref="CommandProperty"/>; a button in the row keeps its own click, and a press that moves further than the platform's tap is a drag.
/// </summary>
internal sealed class RowClick : AvaloniaObject
{
    public static readonly AttachedProperty<ICommand?> CommandProperty =
        AvaloniaProperty.RegisterAttached<RowClick, Control, ICommand?>("Command");

    private static readonly AttachedProperty<(int Pointer, Point At)?> _pressProperty =
        AvaloniaProperty.RegisterAttached<RowClick, Control, (int Pointer, Point At)?>("Press");

    static RowClick() => CommandProperty.Changed.AddClassHandler<Control>(Listen);

    private RowClick()
    {
    }

    public static ICommand? GetCommand(Control control) => control.GetValue(CommandProperty);

    public static void SetCommand(Control control, ICommand? value) => control.SetValue(CommandProperty, value);

    private static void Listen(Control row, AvaloniaPropertyChangedEventArgs change)
    {
        row.ClearValue(_pressProperty);
        row.PointerPressed -= OnPressed;
        row.RemoveHandler(InputElement.PointerMovedEvent, OnMoved);
        row.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);
        row.PointerCaptureLost -= OnCancelled;
        row.DataContextChanged -= OnCancelled;
        row.DetachedFromVisualTree -= OnCancelled;

        if (change.NewValue is not null)
        {
            row.PointerPressed += OnPressed;
            row.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Bubble, handledEventsToo: true);
            row.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Bubble, handledEventsToo: true);
            row.PointerCaptureLost += OnCancelled;
            row.DataContextChanged += OnCancelled;
            row.DetachedFromVisualTree += OnCancelled;
        }
    }

    private static void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control row && e.GetCurrentPoint(row).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed
            && !OnButton(row, e.Source))
        {
            row.SetValue(_pressProperty, (e.Pointer.Id, e.GetPosition(row)));
        }
    }

    private static void OnCancelled(object? sender, EventArgs e)
    {
        if (sender is Control row)
        {
            row.ClearValue(_pressProperty);
        }
    }

    private static void OnMoved(object? sender, PointerEventArgs e)
    {
        if (sender is Control row && row.GetValue(_pressProperty) is { } press && press.Pointer == e.Pointer.Id && !IsTap(row, press.At, e))
        {
            row.ClearValue(_pressProperty);
        }
    }

    private static bool IsTap(Control row, Point pressed, PointerEventArgs e)
    {
        var reach = Application.Current!.PlatformSettings!.GetTapSize(e.Pointer.Type);
        return new Rect(pressed, default(Size)).Inflate(new Thickness(reach.Width, reach.Height)).ContainsExclusive(e.GetPosition(row));
    }

    private static void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control row || row.GetValue(_pressProperty) is not { } press || press.Pointer != e.Pointer.Id || e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        row.ClearValue(_pressProperty);
        if (!e.Handled && IsTap(row, press.At, e) && !OnButton(row, e.Source)
            && GetCommand(row) is { } command && command.CanExecute(null))
        {
            e.Handled = true;
            command.Execute(null);
        }
    }

    private static bool OnButton(Control row, object? source) =>
        (source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { } button && row.IsVisualAncestorOf(button);
}
