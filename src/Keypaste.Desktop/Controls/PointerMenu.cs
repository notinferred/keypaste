using Avalonia.Controls;

namespace Keypaste.Desktop.Controls;

/// <summary>The menu a secondary click opens at the pointer, or the menu key under its row's left edge.</summary>
internal sealed class PointerMenu : MenuFlyout
{
    public PointerMenu() => Placement = PlacementMode.BottomEdgeAlignedLeft;
}
