using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Threading;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Controls;

/// <summary>A tip or chooser that stays against its button as the window zooms.</summary>
internal sealed class Popover : Flyout
{
    internal static bool OpensAboveOrBelow(PlacementMode placement) => Edges(placement) is not null;

    /// <summary>
    /// Stands an open popup <paramref name="gap"/> away from its button, above or below, whichever side has room, at any zoom. An offset would push
    /// one that turns upward over its button, and Avalonia cuts <see cref="Popup.PlacementRect"/> to the button's own bounds.
    /// </summary>
    internal static void KeepAway(Popup popup, double gap)
    {
        if (Edges(popup.Placement) is not var (anchor, gravity))
        {
            return;
        }

        popup.CustomPopupPlacementCallback = place =>
        {
            place.Anchor = anchor;
            place.Gravity = gravity;
            place.AnchorRectangle = place.AnchorRectangle.Inflate(new Thickness(0, gap * InterfaceZoom.Factor));
        };
        popup.Placement = PlacementMode.Custom;
    }

    private static (PopupAnchor Anchor, PopupGravity Gravity)? Edges(PlacementMode placement) => placement switch
    {
        PlacementMode.Top => (PopupAnchor.Top, PopupGravity.Top),
        PlacementMode.Bottom => (PopupAnchor.Bottom, PopupGravity.Bottom),
        PlacementMode.BottomEdgeAlignedLeft => (PopupAnchor.BottomLeft, PopupGravity.BottomRight),
        PlacementMode.BottomEdgeAlignedRight => (PopupAnchor.BottomRight, PopupGravity.BottomLeft),
        _ => null,
    };

    // The target can move with its pane while its bounds in its own row stay the same.
    internal static void FollowResize(Popup popup, Control area)
    {
        if (popup.PlacementTarget is not { } target)
        {
            return;
        }

        var closed = false;
        var original = popup.PlacementRect;
        area.SizeChanged += OnResize;
        popup.Closed += Stop;

        // The old window edge can still constrain the popup until the new layout is complete.
        void OnResize(object? sender, SizeChangedEventArgs e) => Dispatcher.UIThread.Post(PlaceOnTarget, DispatcherPriority.Loaded);

        void PlaceOnTarget()
        {
            if (!closed && popup.IsOpen && target.IsEffectivelyVisible && target.TranslatePoint(default, area) is { } at)
            {
                popup.SetCurrentValue(Popup.PlacementTargetProperty, area);
                popup.PlacementRect = new Rect(at, target.Bounds.Size);
            }
        }

        void Stop(object? sender, EventArgs e)
        {
            closed = true;
            area.SizeChanged -= OnResize;
            popup.Closed -= Stop;
            popup.PlacementRect = original;
            if (ReferenceEquals(popup.PlacementTarget, area))
            {
                popup.SetCurrentValue(Popup.PlacementTargetProperty, target);
            }
        }
    }
}
