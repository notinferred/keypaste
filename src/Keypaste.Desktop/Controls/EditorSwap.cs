using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Hands a value over between the editors that take turns showing it, as its type changes under what is typed: the editor shown takes the keyboard
/// and the caret of the one hidden before the next key, and a text box that is hidden keeps nothing of the value. It also says when the keyboard
/// leaves the value, which is when its type can be guessed, and hands a paste asked for in its text box to whoever decides what it becomes.
/// </summary>
internal sealed class EditorSwap : AvaloniaObject
{
    public static readonly AttachedProperty<bool> KeepsKeyboardProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Panel, bool>("KeepsKeyboard");

    /// <summary>Run once the keyboard leaves the editors for another control; the window going behind another leaves it where it was.</summary>
    public static readonly AttachedProperty<ICommand?> SettleProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Panel, ICommand?>("Settle");

    // The editor that was hidden with the keyboard, until the one shown takes it.
    private static readonly AttachedProperty<InputElement?> _hiddenProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Panel, InputElement?>("Hidden");

    // Where the caret belongs after the text's last change, which the box itself sets only after its text has moved on.
    private static readonly AttachedProperty<int> _caretProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, TextBox, int>("Caret");

    /// <summary>
    /// Run with an <see cref="IBoxPaste"/> in place of a paste into a text box, which then holds only what the command puts there. Set on the box, on
    /// a control whose template holds it, or on the panel of editors it is one of.
    /// </summary>
    public static readonly AttachedProperty<ICommand?> PasteProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Control, ICommand?>("Paste");

    static EditorSwap()
    {
        PasteProperty.Changed.AddClassHandler<Control>((editors, change) =>
        {
            editors.RemoveHandler(TextBox.PastingFromClipboardEvent, OnPasting);

            if (change.NewValue is not null)
            {
                editors.AddHandler(TextBox.PastingFromClipboardEvent, OnPasting);
            }
        });
        KeepsKeyboardProperty.Changed.AddClassHandler<Panel>((editors, change) =>
        {
            editors.RemoveHandler(InputElement.LostFocusEvent, OnLostFocus);

            if (change.NewValue is true)
            {
                editors.AddHandler(InputElement.LostFocusEvent, OnLostFocus, handledEventsToo: true);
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
                OnTextChanged(box, change.GetOldValue<string?>() ?? string.Empty, change.GetNewValue<string?>() ?? string.Empty);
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

    public static ICommand? GetPaste(Control editors) => editors.GetValue(PasteProperty);

    public static void SetPaste(Control editors, ICommand? value) => editors.SetValue(PasteProperty, value);

    private static void OnPasting(object? sender, RoutedEventArgs e)
    {
        // A date picker's own text box is not the panel's.
        if (sender is Control editors && e.Source is TextBox { IsReadOnly: false } box && (box == editors || box.Parent == editors || box.TemplatedParent == editors))
        {
            e.Handled = true;
            GetPaste(editors)?.Execute(new BoxPaste(box));
        }
    }

    private static void OnTextChanged(TextBox box, string old, string text)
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

            // The editor that takes its turn may be shown already, and focus can't move while it is being lost.
            if (editors.Children.FirstOrDefault(other => other != editor && other is { IsVisible: true, Focusable: true }) is { } shown)
            {
                Dispatcher.UIThread.Post(() => TakeKeyboard(editors, shown), DispatcherPriority.Send);
            }
        }
        else if (e.NewFocusedElement is Visual next && !editors.IsVisualAncestorOf(next) && editor is not Control { ContextFlyout.IsOpen: true })
        {
            GetSettle(editors)?.Execute(null);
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
        else if (shown is TextBox plain)
        {
            plain.CaretIndex = plain.Text?.Length ?? 0;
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

    private sealed class BoxPaste(TextBox box) : IBoxPaste
    {
        private string Text => box.Text ?? string.Empty;

        private int Start => Math.Clamp(Math.Min(box.SelectionStart, box.SelectionEnd), 0, Text.Length);

        private int End => Math.Clamp(Math.Max(box.SelectionStart, box.SelectionEnd), 0, Text.Length);

        public bool ReplacesAll => Start == 0 && End == Text.Length;

        public bool TakesLines => box.AcceptsReturn;

        public string With(string pasted) => string.Concat(Text.AsSpan(0, Start), pasted, Text.AsSpan(End));

        // As the box's own paste inserts it, so undo, the selection and the caret follow as they do there.
        public void Insert(string pasted) =>
            box.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Source = box, Text = pasted });
    }
}
