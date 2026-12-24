using System.ComponentModel;
using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>The menu a secondary click opens at the pointer, or the menu key under its row's left edge, as close to it at every zoom.</summary>
internal sealed class PointerMenu : MenuFlyout
{
    public PointerMenu() => Placement = PlacementMode.BottomEdgeAlignedLeft;

    protected override void OnOpening(CancelEventArgs args)
    {
        base.OnOpening(args);
        Popover.Place(this);
    }
}
