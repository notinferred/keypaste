using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>Keeps the keyboard in a value whose editors take turns, as its type changes under what is typed: hiding the editor in use gives it to the one shown.</summary>
internal sealed class EditorSwap : AvaloniaObject
{
    public static readonly AttachedProperty<bool> KeepsKeyboardProperty =
        AvaloniaProperty.RegisterAttached<EditorSwap, Panel, bool>("KeepsKeyboard");

    static EditorSwap() => KeepsKeyboardProperty.Changed.AddClassHandler<Panel>((editors, change) =>
    {
        editors.RemoveHandler(InputElement.LostFocusEvent, OnLostFocus);

        if (change.NewValue is true)
        {
            editors.AddHandler(InputElement.LostFocusEvent, OnLostFocus, handledEventsToo: true);
        }
    });

    private EditorSwap()
    {
    }

    public static bool GetKeepsKeyboard(Panel editors) => editors.GetValue(KeepsKeyboardProperty);

    public static void SetKeepsKeyboard(Panel editors, bool value) => editors.SetValue(KeepsKeyboardProperty, value);

    private static void OnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not Panel { IsEffectivelyVisible: true } editors || e.Source is not Visual { IsEffectivelyVisible: false })
        {
            return;
        }

        // After layout, so the editor just shown has its parts, and before the next key.
        Dispatcher.UIThread.Post(
            () =>
            {
                if (TopLevel.GetTopLevel(editors)?.FocusManager?.GetFocusedElement() is null)
                {
                    editors.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(editor => editor is { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true })?.Focus();
                }
            },
            DispatcherPriority.Loaded);
    }
}
