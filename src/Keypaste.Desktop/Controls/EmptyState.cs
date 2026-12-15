using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// What a list or page shows while it has nothing: one muted line saying so and, as its content, the one next step as a link (DESIGN, Empty and error states).
/// </summary>
/// <remarks>It centres itself in the room the list leaves, so every empty place reads the same.</remarks>
internal sealed class EmptyState : ContentControl
{
    internal static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<EmptyState, string?>(nameof(Text));

    internal string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }
}
