using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A muted line for an empty pane or table, with its available actions as content.
/// </summary>
internal sealed class EmptyState : ContentControl
{
    internal static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Text));

    internal static readonly StyledProperty<string?> MachineWordsProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(MachineWords));

    /// <summary>Terms such as .env that need the same type as a file name.</summary>
    internal string? MachineWords
    {
        get => GetValue(MachineWordsProperty);
        set => SetValue(MachineWordsProperty, value);
    }

    internal string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
