using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Hands a value over between the editors that take turns showing it, as its type changes under what is typed: the editor shown takes the keyboard
/// and the caret of the one hidden before the next key, and a text box that is hidden keeps nothing of the value. It also says when a value is
/// complete, pasted or left, which is when its type can be guessed.
/// </summary>
internal sealed class EditorSwap : AvaloniaObject
{
    public static readonly AttachedProperty<bool> KeepsKeyboardProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Panel, bool>("KeepsKeyboard");

    /// <summary>Run with true once a paste is in a text box, and with false once the keyboard leaves the editors.</summary>
    public static readonly AttachedProperty<ICommand?> SettleProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Panel, ICommand?>("Settle");

    // The editor that was hidden with the keyboard, until the one shown takes it.
    private static readonly AttachedProperty<InputElement?> _hiddenProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Panel, InputElement?>("Hidden");

    // Where the caret belongs after the text's last change, which the box itself sets only after its text has moved on.
    private static readonly AttachedProperty<int> _caretProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, TextBox, int>("Caret");

    private static readonly AttachedProperty<bool> _pastingProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, TextBox, bool>("Pasting");

    static EditorSwap()
    {
        KeepsKeyboardProperty.Changed.AddClassHandler<Panel>((editors, change) =>
        {
            editors.RemoveHandler(InputElement.LostFocusEvent, OnLostFocus);
            editors.RemoveHandler(InputElement.TextInputEvent, OnTextInput);
            editors.RemoveHandler(TextBox.PastingFromClipboardEvent, OnPasting);

            if (change.NewValue is true)
            {
                editors.AddHandler(InputElement.LostFocusEvent, OnLostFocus, handledEventsToo: true);
                editors.AddHandler(InputElement.TextInputEvent, OnTextInput, RoutingStrategies.Tunnel);
                editors.AddHandler(TextBox.PastingFromClipboardEvent, OnPasting, handledEventsToo: true);
            }
        });
        Visual.IsVisibleProperty.Changed.AddClassHandler<InputElement>((editor, change) =>
        {
            if (editor.Parent is not Panel editors || !GetKeepsKeyboard(editors))
            {
                return;
            }

            if (change.NewValue is true)
            {
                TakeKeyboard(editors, editor);
            }
            else if (editor is TextBox box)
            {
                Dispatcher.UIThread.Post(() => Forget(box));
            }
        });
        TextBox.TextProperty.Changed.AddClassHandler<TextBox>((box, change) =>
        {
            if (box.Parent is Panel editors && GetKeepsKeyboard(editors))
            {
                OnTextChanged(editors, box, change.GetOldValue<string?>() ?? string.Empty, change.GetNewValue<string?>() ?? string.Empty);
            }
        });
    }

    private EditorSwap()
    {
    }

    public static bool GetKeepsKeyboard(Panel editors) => editors.GetValue(KeepsKeyboardProperty);

    public static void SetKeepsKeyboard(Panel editors, bool value) => editors.SetValue(KeepsKeyboardProperty, value);

    public static ICommand? GetSettle(Panel editors) => editors.GetValue(SettleProperty);

    public static void SetSettle(Panel editors, ICommand? value) => editors.SetValue(SettleProperty, value);

    private static void OnTextInput(object? sender, TextInputEventArgs e) => (e.Source as TextBox)?.ClearValue(_pastingProperty);

    private static void OnPasting(object? sender, RoutedEventArgs e) => (e.Source as TextBox)?.SetValue(_pastingProperty, true);

    private static void OnTextChanged(Panel editors, TextBox box, string old, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        var start = Math.Min(box.SelectionStart, box.SelectionEnd);
        var end = Math.Max(box.SelectionStart, box.SelectionEnd);

        // Delete takes what follows the caret. Every other change ends at the caret, so what followed it still does.
        var deleted = start == end && text.Length < old.Length && start <= text.Length && text.AsSpan().StartsWith(old.AsSpan(0, start));
        box.SetValue(_caretProperty, deleted ? start : Math.Clamp(text.Length - (old.Length - end), 0, text.Length));

        if (box.GetValue(_pastingProperty))
        {
            box.ClearValue(_pastingProperty);

            // Once the box has written the paste, since it ignores what its source changes until then.
            Dispatcher.UIThread.Post(() => GetSettle(editors)?.Execute(true), DispatcherPriority.Send);
        }
    }

    private static void OnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not Panel { IsEffectivelyVisible: true } editors || e.Source is not InputElement editor)
        {
            return;
        }

        if (!editor.IsEffectivelyVisible)
        {
            editors.SetValue(_hiddenProperty, editor);
        }
        else if (!(e.NewFocusedElement is Visual next && editors.IsVisualAncestorOf(next)) && editor is not Control { ContextFlyout.IsOpen: true })
        {
            GetSettle(editors)?.Execute(false);
        }
    }

    private static void TakeKeyboard(Panel editors, InputElement shown)
    {
        if (editors.GetValue(_hiddenProperty) is not { } hidden)
        {
            return;
        }

        editors.ClearValue(_hiddenProperty);

        if (TopLevel.GetTopLevel(editors)?.FocusManager?.GetFocusedElement() is not null)
        {
            return;
        }

        // An editor never shown before has no parts to take the keyboard yet.
        (shown as TemplatedControl)?.ApplyTemplate();
        shown.Focus();

        if (hidden is TextBox box && (shown as SecretEditor ?? (shown as MaskedInput)?.Editor) is { } masked)
        {
            var caret = box.GetValue(_caretProperty);
            masked.Select(caret, caret);
        }
    }

    // A binding ignores what its source changes while the box writes to it, so the box is read again once it has written.
    private static void Forget(TextBox box)
    {
        if (box.IsVisible)
        {
            return;
        }

        BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateTarget();
        box.IsUndoEnabled = false;
        box.IsUndoEnabled = true;
    }
}
