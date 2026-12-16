using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The platform's paste chord pressed anywhere inside a control runs a command, as a paste into a stage's card plans its
/// <c>.env</c>; an input inside it keeps its own paste.
/// </summary>
internal sealed class PasteAnywhere : AvaloniaObject
{
    public static readonly AttachedProperty<ICommand?> CommandProperty =
        AvaloniaProperty.RegisterAttached<PasteAnywhere, Control, ICommand?>("Command");

    static PasteAnywhere() => CommandProperty.Changed.AddClassHandler<Control>(Listen);

    private PasteAnywhere()
    {
    }

    public static ICommand? GetCommand(Control control) => control.GetValue(CommandProperty);

    public static void SetCommand(Control control, ICommand? value) => control.SetValue(CommandProperty, value);

    private static void Listen(Control control, AvaloniaPropertyChangedEventArgs change)
    {
        control.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        control.AddHandler(InputElement.KeyDownEvent, OnKeyDown);
    }

    private static void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Asked of the platform, as SecretEditor asks it: Cmd+V on macOS, Ctrl+V and Shift+Insert elsewhere, never Win+V.
        var gestures = Application.Current?.PlatformSettings?.HotkeyConfiguration.Paste ?? [];

        if (e.Handled || sender is not Control control || e.Source is TextBox or SecretEditor || !gestures.Any(gesture => gesture.Matches(e)))
        {
            return;
        }

        if (GetCommand(control) is { } command && command.CanExecute(null))
        {
            e.Handled = true;
            command.Execute(null);
        }
    }
}
