using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Keypaste.Desktop.Controls;

/// <summary>A tip or chooser that stays against its button as the window zooms.</summary>
internal sealed class Popover : Flyout
{
    protected override void OnOpening(CancelEventArgs args)
    {
        base.OnOpening(args);
        Place(this);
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
