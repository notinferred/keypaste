using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>Scrolls a text box of several lines by whole lines, so none is cut at its edge, as a <see cref="SecretEditor"/> does.</summary>
internal sealed class LineScroll
{
    /// <summary>How many lines one notch of the wheel moves.</summary>
    internal const int LinesPerNotch = 3;

    public static readonly AttachedProperty<bool> IsOnProperty = AvaloniaProperty.RegisterAttached<LineScroll, TextBox, bool>("IsOn");

    // The part of a line a slow scroll has asked for and not yet moved.
    private static readonly AttachedProperty<double> _restProperty = AvaloniaProperty.RegisterAttached<LineScroll, TextBox, double>("Rest");

    static LineScroll() => IsOnProperty.Changed.AddClassHandler<TextBox>((box, change) =>
    {
        box.RemoveHandler(InputElement.PointerWheelChangedEvent, OnWheel);
        box.RemoveHandler(InputElement.PointerReleasedEvent, OnReleased);

        if (change.GetNewValue<bool>())
        {
            box.AddHandler(InputElement.PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
            box.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        }
    });

    private LineScroll()
    {
    }

    public static bool GetIsOn(TextBox box) => box.GetValue(IsOnProperty);

    public static void SetIsOn(TextBox box, bool value) => box.SetValue(IsOnProperty, value);

    // At either end the wheel is the page's again.
    private static void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not TextBox box || Scroller(box) is not { } scroller)
        {
            return;
        }

        var end = scroller.Extent.Height - scroller.Viewport.Height;
        if (e.Delta.Y > 0 ? scroller.Offset.Y <= 0 : scroller.Offset.Y >= end)
        {
            box.SetValue(_restProperty, 0);
            return;
        }

        var lines = box.GetValue(_restProperty) - (e.Delta.Y * LinesPerNotch);
        var whole = Math.Truncate(lines);
        box.SetValue(_restProperty, lines - whole);
        scroller.Offset = scroller.Offset.WithY(Math.Clamp(scroller.Offset.Y + (whole * box.LineHeight), 0, end));
        e.Handled = true;
    }

    // The thumb moves freely while it is dragged and comes to rest at a line.
    private static void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is TextBox box && Scroller(box) is { } scroller)
        {
            scroller.Offset = scroller.Offset.WithY(Math.Round(scroller.Offset.Y / box.LineHeight) * box.LineHeight);
        }
    }

    private static ScrollViewer? Scroller(TextBox box) =>
        double.IsNaN(box.LineHeight) ? null : box.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
}
