using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Removable tags and the input whose Return adds one and whose Backspace, while it is empty, removes the last. The item's Edit owns the draft,
/// suggestions, what was removed and the cancel action. The keyboard goes to the input after a tag is removed or comes back.
/// </summary>
internal sealed class TagEditor : ContentControl
{
    internal static readonly StyledProperty<IReadOnlyList<EntryTagChip>?> TagsProperty =
        AvaloniaProperty.Register<TagEditor, IReadOnlyList<EntryTagChip>?>(nameof(Tags));

    internal static readonly StyledProperty<ICommand?> AddCommandProperty =
        AvaloniaProperty.Register<TagEditor, ICommand?>(nameof(AddCommand));

    internal static readonly StyledProperty<ICommand?> RemoveLastCommandProperty =
        AvaloniaProperty.Register<TagEditor, ICommand?>(nameof(RemoveLastCommand));

    internal static readonly StyledProperty<ICommand?> RestoreCommandProperty =
        AvaloniaProperty.Register<TagEditor, ICommand?>(nameof(RestoreCommand));

    private bool _backspaceDown;

    static TagEditor()
    {
        KeyDownEvent.AddClassHandler<TagEditor>((editor, e) => editor.OnKeyPressed(e), RoutingStrategies.Tunnel);
        KeyUpEvent.AddClassHandler<TagEditor>((editor, e) => editor._backspaceDown &= e.Key != Key.Back, RoutingStrategies.Tunnel);
        LostFocusEvent.AddClassHandler<TagEditor>((editor, _) => editor._backspaceDown &= editor.IsKeyboardFocusWithin);
        Button.ClickEvent.AddClassHandler<TagEditor>((editor, e) => editor.KeepKeyboard(e));
        TagsProperty.Changed.AddClassHandler<TagEditor>((editor, _) => Dispatcher.UIThread.Post(editor.ForgetEmptiedText));
    }

    internal IReadOnlyList<EntryTagChip>? Tags
    {
        get => GetValue(TagsProperty);
        set => SetValue(TagsProperty, value);
    }

    internal ICommand? AddCommand
    {
        get => GetValue(AddCommandProperty);
        set => SetValue(AddCommandProperty, value);
    }

    /// <summary>Removes the last tag, for a fresh press of Backspace in the empty input.</summary>
    internal ICommand? RemoveLastCommand
    {
        get => GetValue(RemoveLastCommandProperty);
        set => SetValue(RemoveLastCommandProperty, value);
    }

    /// <summary>Brings back the last removed tag, which Undo does while the keyboard is here and the input has no text of its own to undo.</summary>
    internal ICommand? RestoreCommand
    {
        get => GetValue(RestoreCommandProperty);
        set => SetValue(RestoreCommandProperty, value);
    }

    private TextBox? Input => (Content as Visual)?.GetVisualDescendants().OfType<TextBox>().FirstOrDefault();

    internal bool CanRestore => RestoreCommand?.CanExecute(null) == true;

    internal void Restore()
    {
        Input?.Focus();
        RestoreCommand?.Execute(null);
    }

    private void OnKeyPressed(KeyEventArgs e)
    {
        if (e.Key == Key.Back)
        {
            RemoveOnBackspace(e);
        }
        else
        {
            AddOnReturn(e);
        }
    }

    // A held key repeats its press with no release between, so emptying the text never runs on into the tags.
    private void RemoveOnBackspace(KeyEventArgs e)
    {
        var fresh = !_backspaceDown;
        _backspaceDown = true;

        if (fresh && e.KeyModifiers == KeyModifiers.None && Input is { IsFocused: true } input && string.IsNullOrEmpty(input.Text)
            && RemoveLastCommand is { } remove && remove.CanExecute(null))
        {
            remove.Execute(null);
            e.Handled = true;
        }
    }

    // A button raises its click before its command runs, so the keyboard leaves the tag while the tag is still there.
    private void KeepKeyboard(RoutedEventArgs e)
    {
        if (e.Source is Button { DataContext: EntryTagChip })
        {
            Input?.Focus();
        }
    }

    // Text that became a tag, or was erased before one went, is no longer the input's own to undo.
    private void ForgetEmptiedText()
    {
        if (Input is { Text: null or "" } input)
        {
            input.IsUndoEnabled = false;
            input.IsUndoEnabled = true;
        }
    }

    // An open list of suggestions would take Return to close itself, and the tag would not be added.
    private void AddOnReturn(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && Content is AutoCompleteBox { IsDropDownOpen: true, IsKeyboardFocusWithin: true }
            && AddCommand is { } add && add.CanExecute(null))
        {
            add.Execute(null);
            e.Handled = true;
        }
    }
}
