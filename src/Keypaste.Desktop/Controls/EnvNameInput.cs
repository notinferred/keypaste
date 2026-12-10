using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A variable's Name box: what is typed becomes a name as it is typed (<see cref="EnvNameTyping"/>), <c>=</c> moves on to
/// <see cref="ValueInputProperty"/>'s input, and a paste goes to <see cref="PasteProperty"/>'s command instead of into the box, since it may hold values.
/// </summary>
internal sealed class EnvNameInput : AvaloniaObject
{
    /// <summary>What a paste into the box runs; the box itself never takes pasted text.</summary>
    public static readonly AttachedProperty<ICommand?> PasteProperty =
        AvaloniaProperty.RegisterAttached<EnvNameInput, TextBox, ICommand?>("Paste");

    /// <summary>Where <c>=</c> moves the keyboard: the Value.</summary>
    public static readonly AttachedProperty<InputElement?> ValueInputProperty =
        AvaloniaProperty.RegisterAttached<EnvNameInput, TextBox, InputElement?>("ValueInput");

    static EnvNameInput() => PasteProperty.Changed.AddClassHandler<TextBox>(Listen);

    private EnvNameInput()
    {
    }

    public static ICommand? GetPaste(TextBox box) => box.GetValue(PasteProperty);

    public static void SetPaste(TextBox box, ICommand? value) => box.SetValue(PasteProperty, value);

    public static InputElement? GetValueInput(TextBox box) => box.GetValue(ValueInputProperty);

    public static void SetValueInput(TextBox box, InputElement? value) => box.SetValue(ValueInputProperty, value);

    private static void Listen(TextBox box, AvaloniaPropertyChangedEventArgs change)
    {
        box.RemoveHandler(InputElement.TextInputEvent, OnTextInput);
        box.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
        box.RemoveHandler(TextBox.PastingFromClipboardEvent, OnPasting);
        box.AddHandler(TextBox.PastingFromClipboardEvent, OnPasting);
    }

    private static void OnTextInput(object? sender, TextInputEventArgs e)
    {
        if (sender is not TextBox box || e.Text is not { } typed)
        {
            return;
        }

        var equals = typed.IndexOf('=', StringComparison.Ordinal);
        var text = box.Text ?? string.Empty;
        var start = Math.Min(box.SelectionStart, box.SelectionEnd);
        var end = Math.Max(box.SelectionStart, box.SelectionEnd);
        var kept = text.Remove(start, Math.Min(end, text.Length) - start);
        var inserted = EnvNameTyping.Inserted(kept, start, equals < 0 ? typed : typed[..equals]);

        if (inserted.Length == 0)
        {
            e.Handled = true;
        }
        else
        {
            e.Text = inserted;
        }

        // NAME= reads as the name done: the value goes in the Value, never in this box, which shows what it holds.
        if (equals >= 0)
        {
            GetValueInput(box)?.Focus(NavigationMethod.Tab);
        }
    }

    private static void OnPasting(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox box && GetPaste(box) is { } paste)
        {
            e.Handled = true;

            if (paste.CanExecute(null))
            {
                paste.Execute(null);
            }
        }
    }
}
