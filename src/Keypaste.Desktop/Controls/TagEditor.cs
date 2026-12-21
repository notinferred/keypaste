using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Keypaste.Desktop.Presentation;

namespace Keypaste.Desktop.Controls;

/// <summary>Removable tags and the input that adds one. Each form owns its draft, suggestions and cancel action.</summary>
internal sealed class TagEditor : ContentControl
{
    internal static readonly StyledProperty<IReadOnlyList<EntryTagChip>?> TagsProperty =
        AvaloniaProperty.Register<TagEditor, IReadOnlyList<EntryTagChip>?>(nameof(Tags));

    internal static readonly StyledProperty<ICommand?> AddCommandProperty =
        AvaloniaProperty.Register<TagEditor, ICommand?>(nameof(AddCommand));

    internal static readonly StyledProperty<bool> ShowAddLabelProperty =
        AvaloniaProperty.Register<TagEditor, bool>(nameof(ShowAddLabel));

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
}
