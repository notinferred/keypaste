using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;

namespace Keypaste.Desktop.Controls;

/// <summary>A tip or chooser that stays against its button as the window zooms.</summary>
internal sealed class Popover : Flyout
{
    protected override void OnOpening(CancelEventArgs args)
    {
        base.OnOpening(args);
        Place(this);
    }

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

    // Avalonia subtracts the unscaled margin but draws a scaled shadow. Take the extra room off the edge against the button.
    internal static void Place(PopupFlyoutBase flyout, double gap = 0)
    {
        if (flyout.Target is not { } button
            || TopLevel.GetTopLevel(button) is not { } window
            || button.TranslatePoint(default, window) is not { } top
            || button.TranslatePoint(new Point(0, button.Bounds.Height), window) is not { } bottom)
        {
            return;
        }

        var zoom = button.Bounds.Height > 0 ? (bottom.Y - top.Y) / button.Bounds.Height : 1;
        var shadow = (Thickness)button.FindResource("KpMenuShadowRoom")!;
        var side = flyout.Placement switch
        {
            PlacementMode.BottomEdgeAlignedLeft => -shadow.Left,
            PlacementMode.BottomEdgeAlignedRight or PlacementMode.LeftEdgeAlignedBottom => shadow.Right,
            _ => 0,
        };

        flyout.HorizontalOffset = (button.FlowDirection == FlowDirection.RightToLeft ? -side : side) * (zoom - 1);
        flyout.VerticalOffset = flyout.Placement == PlacementMode.LeftEdgeAlignedBottom
            ? shadow.Bottom * (zoom - 1)
            : (gap * zoom) - (shadow.Top * (zoom - 1));
    }
}
