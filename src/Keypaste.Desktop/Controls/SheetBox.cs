using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Keypaste.Desktop.Controls;

/// <summary>A dialog's frame. Use sheet over a scrim and windowed inside a separate window.</summary>
/// <remarks>Its look is its ControlTheme in Theme/Parts/Parts.axaml.</remarks>
internal sealed class SheetBox : ContentControl
{
    internal static readonly StyledProperty<BoxShadows> BoxShadowProperty = Border.BoxShadowProperty.AddOwner<SheetBox>();

    internal static readonly StyledProperty<bool> HasSingleTabStopProperty =
        AvaloniaProperty.Register<SheetBox, bool>(nameof(HasSingleTabStop));

    internal BoxShadows BoxShadow
    {
        get => GetValue(BoxShadowProperty);
        set => SetValue(BoxShadowProperty, value);
    }

    internal bool HasSingleTabStop
    {
        get => GetValue(HasSingleTabStopProperty);
        set => SetValue(HasSingleTabStopProperty, value);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // Tab cycles back to the same button, so its pointer focus must end before keyboard focus can draw a ring.
        if (HasSingleTabStop && !e.Handled && e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift &&
            e.Source is Button button && !button.Classes.Contains(":focus-visible"))
        {
            TopLevel.GetTopLevel(this)?.FocusManager?.Focus(null);
            e.Handled = button.Focus(NavigationMethod.Tab, e.KeyModifiers);
        }
    }
}
