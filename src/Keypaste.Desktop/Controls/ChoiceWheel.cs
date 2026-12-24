using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Keypaste.Desktop.Controls;

/// <summary>Keeps the wheel from changing a closed choice, so it scrolls the page under the pointer instead.</summary>
/// <remarks>
/// Avalonia's combo box moves to the next row at each notch while it has the keyboard, as it does just after a row is picked, so scrolling on would
/// change a setting unseen. The event is held back from the box and handed on to whatever scrolls around it.
/// </remarks>
internal static class ChoiceWheel
{
    private static bool _installed;

    /// <summary>Starts watching every choice, once for the app's life.</summary>
    internal static void Install()
    {
        if (!_installed)
        {
            _installed = true;
            InputElement.PointerWheelChangedEvent.AddClassHandler<ComboBox>((box, e) => Mark(box, e, handled: true), RoutingStrategies.Tunnel);
            InputElement.PointerWheelChangedEvent.AddClassHandler<ComboBox>((box, e) => Mark(box, e, handled: false), RoutingStrategies.Bubble, handledEventsToo: true);
        }
    }

    // Avalonia's own handler runs between the two and passes over an event already handled.
    private static void Mark(ComboBox box, PointerWheelEventArgs e, bool handled)
    {
        if (!box.IsDropDownOpen)
        {
            e.Handled = handled;
        }
    }
}
