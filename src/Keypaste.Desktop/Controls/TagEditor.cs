using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>Removable tags and the input whose Return adds one. Each form owns its draft, suggestions and cancel action.</summary>
internal sealed class TagEditor : ContentControl
{
    internal static readonly StyledProperty<IReadOnlyList<EntryTagChip>?> TagsProperty =
        AvaloniaProperty.Register<TagEditor, IReadOnlyList<EntryTagChip>?>(nameof(Tags));

    internal static readonly StyledProperty<ICommand?> AddCommandProperty =
        AvaloniaProperty.Register<TagEditor, ICommand?>(nameof(AddCommand));

    internal static readonly StyledProperty<bool> ShowAddLabelProperty =
        AvaloniaProperty.Register<TagEditor, bool>(nameof(ShowAddLabel));

    static TagEditor() => KeyDownEvent.AddClassHandler<TagEditor>((editor, e) => editor.AddOnReturn(e), RoutingStrategies.Tunnel);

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

    internal bool ShowAddLabel
    {
        get => GetValue(ShowAddLabelProperty);
        set => SetValue(ShowAddLabelProperty, value);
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
