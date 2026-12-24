using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The room a menu or popover keeps round its box for its shadow, which counts neither toward where it stands nor toward whether it fits.
/// </summary>
/// <remarks>
/// Avalonia takes a popup's margin off its size before placing it, but reads that margin as written, although the popup draws it at the
/// window's zoom. The margin is therefore set at the zoom, and the host's padding takes back what the zoom would add to it a second time.
/// </remarks>
internal static class ShadowRoom
{
    public static readonly AttachedProperty<Thickness> OfProperty =
        AvaloniaProperty.RegisterAttached<Control, Thickness>("Of", typeof(ShadowRoom));

    static ShadowRoom()
    {
        OfProperty.Changed.AddClassHandler<Control>((box, change) =>
        {
            box.AttachedToVisualTree -= OnAttached;

            if (change.GetNewValue<Thickness>() != default)
            {
                box.AttachedToVisualTree += OnAttached;
            }

            Keep(box);
        });
        PopupRoot.TransformProperty.Changed.AddClassHandler<ContentControl>((host, _) =>
        {
            if (host.Content is Control box && GetOf(box) != default)
            {
                Keep(box);
            }
        });
    }

    public static Thickness GetOf(Control control) => control.GetValue(OfProperty);

    public static void SetOf(Control control, Thickness value) => control.SetValue(OfProperty, value);

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => Keep((Control)sender!);

    // A box shown anywhere but in a popup, as in a sheet of samples, keeps its own margin.
    private static void Keep(Control box)
    {
        if (box.GetVisualAncestors().OfType<ContentControl>().FirstOrDefault(ancestor => ancestor is PopupRoot or OverlayPopupHost) is { } host)
        {
            var room = GetOf(box);
            var zoom = host.GetValue(PopupRoot.TransformProperty)?.Value.M11 ?? 1;
            box.SetCurrentValue(Layoutable.MarginProperty, room * zoom);
            host.SetCurrentValue(Decorator.PaddingProperty, room * (1 - zoom));
        }
    }
}
