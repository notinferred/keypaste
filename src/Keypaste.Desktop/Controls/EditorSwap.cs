using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Hands a value over between the editors that take turns showing it, as its type changes under what is typed: the editor shown takes the keyboard,
/// the caret and the selection of the one hidden, and a text box that is hidden keeps nothing of the value.
/// </summary>
internal sealed class EditorSwap : AvaloniaObject
{
    public static readonly AttachedProperty<bool> KeepsKeyboardProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Panel, bool>("KeepsKeyboard");

    static EditorSwap()
    {
        KeepsKeyboardProperty.Changed.AddClassHandler<Panel>((editors, change) =>
        {
            editors.RemoveHandler(InputElement.LostFocusEvent, OnLostFocus);

            if (change.NewValue is true)
            {
                editors.AddHandler(InputElement.LostFocusEvent, OnLostFocus, handledEventsToo: true);
            }
        });
        Visual.IsVisibleProperty.Changed.AddClassHandler<TextBox>((box, change) =>
        {
            if (change.NewValue is false && box.Parent is Panel editors && GetKeepsKeyboard(editors))
            {
                // After the caret is read, since the box loses it with its text.
                Dispatcher.UIThread.Post(() => Forget(box), DispatcherPriority.Normal);
            }
        });
    }

    private EditorSwap()
    {
    }

    public static bool GetKeepsKeyboard(Panel editors) => editors.GetValue(KeepsKeyboardProperty);

    public static void SetKeepsKeyboard(Panel editors, bool value) => editors.SetValue(KeepsKeyboardProperty, value);

    private static void OnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not Panel { IsEffectivelyVisible: true } editors || e.Source is not Visual { IsEffectivelyVisible: false } hidden)
        {
            return;
        }

        var selection = (Anchor: 0, Caret: 0);

        // A text box hidden by the key it is taking places its caret after that key only once it has lost the keyboard.
        Dispatcher.UIThread.Post(
            () => selection = hidden is TextBox box ? (box.SelectionStart == box.SelectionEnd ? box.CaretIndex : box.SelectionStart, box.CaretIndex) : selection,
            DispatcherPriority.Send);

        // After layout, so the editor just shown has its parts, and before the next key.
        Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(editors)?.FocusManager?.GetFocusedElement() is not null)
                {
                    return;
                }

                var shown = editors.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(editor => editor is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true });
                shown?.Focus();

                if (hidden is TextBox && (shown as SecretEditor ?? (shown as MaskedInput)?.Editor) is { } masked)
                {
                    masked.Select(selection.Anchor, selection.Caret);
                }
            },
            DispatcherPriority.Loaded);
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
