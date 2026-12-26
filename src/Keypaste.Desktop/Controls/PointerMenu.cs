using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>The menu a secondary click opens at the pointer, or the menu key under its row's left edge.</summary>
internal class PointerMenu : MenuFlyout
{
    public PointerMenu() => Placement = PlacementMode.BottomEdgeAlignedLeft;

    /// <summary>How far from the button that asked for it the menu opens; NaN at the pointer or its row's edge.</summary>
    internal double Gap { get; set; } = double.NaN;

    protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
    {
        var shown = base.ShowAtCore(placementTarget, showAtPointer);

        if (shown && !double.IsNaN(Gap))
        {
            Popover.KeepAway(Popup, Gap);
        }

        return shown;
    }

    protected override void OnOpened()
    {
        base.OnOpened();

        // A key down since before the menu opened chooses nothing in it.
        if (Popup.Child is { } presenter)
        {
            RowKeys.WaitForHeld(presenter);
        }
    }
}
