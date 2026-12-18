using Avalonia.Controls;

namespace Keypaste.Desktop.Views.Items;

/// <summary>Items' list pane: layout and bindings only; the screen around it (<see cref="EntriesView"/>) handles its rows' keys, presses and drags through <c>Rows</c>.</summary>
internal sealed partial class ItemListView : UserControl
{
    public ItemListView() => InitializeComponent();
}
