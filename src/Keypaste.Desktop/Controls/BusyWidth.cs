using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;

namespace Keypaste.Desktop.Controls;

/// <summary>Keeps a button as wide as it was while it says it is working, so the button beside it stays in place; longer words still widen it.</summary>
internal sealed class BusyWidth : AvaloniaObject
{
    public static readonly AttachedProperty<bool> KeepsProperty =
        AvaloniaProperty.RegisterAttached<BusyWidth, Button, bool>("Keeps");

    private static readonly AttachedProperty<IDisposable?> _keptProperty =
        AvaloniaProperty.RegisterAttached<BusyWidth, Button, IDisposable?>("Kept");

    static BusyWidth() => KeepsProperty.Changed.AddClassHandler<Button>(Keep);

    private BusyWidth()
    {
    }

    public static bool GetKeeps(Button button) => button.GetValue(KeepsProperty);

    public static void SetKeeps(Button button, bool value) => button.SetValue(KeepsProperty, value);

    private static void Keep(Button button, AvaloniaPropertyChangedEventArgs change)
    {
        button.GetValue(_keptProperty)?.Dispose();

        // A stretched button takes its column's width whatever its words, and must still follow a window made narrower.
        var keeps = change.GetNewValue<bool>() && button.HorizontalAlignment != HorizontalAlignment.Stretch;
        button.SetValue(_keptProperty, keeps ? button.SetValue(Layoutable.MinWidthProperty, Math.Max(button.MinWidth, button.Bounds.Width), BindingPriority.Animation) : null);
    }
}
