using System.Windows.Input;
using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Keypaste.Desktop.Controls;

/// <summary>Runs a command on a double-click or double-tap, as a stage's segment renames it in place.</summary>
internal sealed class DoubleTapCommand : AvaloniaObject
{
    public static readonly AttachedProperty<ICommand?> CommandProperty =
        AvaloniaProperty.RegisterAttached<DoubleTapCommand, InputElement, ICommand?>("Command");

    static DoubleTapCommand() => CommandProperty.Changed.AddClassHandler<InputElement>(Listen);

    private DoubleTapCommand()
    {
    }

    public static ICommand? GetCommand(InputElement element) => element.GetValue(CommandProperty);

    public static void SetCommand(InputElement element, ICommand? value) => element.SetValue(CommandProperty, value);

    private static void Listen(InputElement element, AvaloniaPropertyChangedEventArgs change)
    {
        element.RemoveHandler(InputElement.DoubleTappedEvent, OnDoubleTapped);
        element.AddHandler(InputElement.DoubleTappedEvent, OnDoubleTapped, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static void OnDoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (sender is InputElement element && GetCommand(element) is { } command && command.CanExecute(null))
        {
            e.Handled = true;
            command.Execute(null);
        }
    }
}
