using Avalonia;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A full-window vault screen (lock, unlock, create, restore): the item pane's tint over the backdrop, the wordmark at its one place
/// above, the screen's column centred under the title bar as its content, and a row of quiet links at its foot.
/// </summary>
/// <remarks>A lock inside the main window shows no wordmark, since the sidebar already names the vault.</remarks>
internal sealed class VaultScreen : ContentControl
{
    internal static readonly StyledProperty<object?> FootProperty =
        AvaloniaProperty.Register<VaultScreen, object?>(nameof(Foot));

    internal static readonly StyledProperty<bool> ShowsMarkProperty =
        AvaloniaProperty.Register<VaultScreen, bool>(nameof(ShowsMark), defaultValue: true);

    /// <summary>The links at the screen's foot.</summary>
    internal object? Foot
    {
        get => GetValue(FootProperty);
        set => SetValue(FootProperty, value);
    }

    /// <summary>Whether the screen heads with the wordmark: every full-window vault screen does.</summary>
    internal bool ShowsMark
    {
        get => GetValue(ShowsMarkProperty);
        set => SetValue(ShowsMarkProperty, value);
    }
}
