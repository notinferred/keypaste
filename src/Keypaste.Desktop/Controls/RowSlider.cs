using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// A row's slider, which answers the pointer over all of its room: a press moves the thumb there and goes on as a drag until it is let go, and a thumb that is
/// caught stays under the pointer where it was caught. A press on its row's label gives it the keyboard.
/// </summary>
[PseudoClasses(":pressed")]
internal class RowSlider : Slider
{
    private FieldRow? _row;
    private IPointer? _drag;

    // How far from the thumb's middle it was caught.
    private double _caught;

    public RowSlider()
    {
        // Before the slider's own handlers, which answer only its line and move a thumb's middle to where it is caught.
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _row = this.FindAncestorOfType<FieldRow>();
        _row?.AddHandler(PointerPressedEvent, OnRowPressed);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _row?.RemoveHandler(PointerPressedEvent, OnRowPressed);
        _row = null;
    }

    protected override Type StyleKeyOverride => typeof(Slider);

    /// <summary>Takes a place along the travel, from 0 to 1.</summary>
    protected virtual void MoveTo(double place) => SetCurrentValue(ValueProperty, Math.Round(Minimum + (place * (Maximum - Minimum))));

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _drag = null;
        PseudoClasses.Set(":pressed", false);
    }

    // The label is the slider's own, as a caption is its checkbox's; the number and the slider answered their presses already.
    private void OnRowPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.Handled && IsEffectivelyEnabled && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            Focus(NavigationMethod.Pointer);
            e.Handled = true;
        }
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_drag is not null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || FindTrack() is not { Thumb: { } thumb } track)
        {
            return;
        }

        var at = e.GetPosition(track);
        _drag = e.Pointer;
        _drag.Capture(this);
        PseudoClasses.Set(":pressed", true);
        Focus(NavigationMethod.Pointer);
        var onThumb = thumb.Bounds.Contains(at);
        _caught = onThumb ? at.X - thumb.Bounds.Center.X : 0;

        if (!onThumb)
        {
            Follow(track, thumb, at.X);
        }

        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer == _drag && FindTrack() is { Thumb: { } thumb } track)
        {
            Follow(track, thumb, e.GetPosition(track).X - _caught);
            e.Handled = true;
        }
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer == _drag)
        {
            _drag.Capture(null);
            e.Handled = true;
        }
    }

    private Track? FindTrack() => this.GetVisualDescendants().OfType<Track>().FirstOrDefault();

    private void Follow(Track track, Thumb thumb, double middle)
    {
        var travel = track.Bounds.Width - thumb.Bounds.Width;

        if (travel > 0)
        {
            MoveTo(Math.Clamp((middle - (thumb.Bounds.Width / 2)) / travel, 0, 1));
        }
    }
}
