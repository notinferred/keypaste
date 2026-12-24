using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;

namespace Keypaste.Desktop.Controls;

/// <summary>A tip or chooser that stays against its button as the window zooms.</summary>
internal sealed class Popover : Flyout
{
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
