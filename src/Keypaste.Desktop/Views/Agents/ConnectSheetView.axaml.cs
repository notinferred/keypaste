using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Views.Agents;

/// <summary>The sheet that connects an AI tool.</summary>
internal sealed partial class ConnectSheetView : UserControl
{
    public ConnectSheetView()
    {
        AvaloniaXamlLoader.Load(this);

        // The tiles are replaced when the lines they answer change, even if the choice stays open.
        var tiles = this.FindControl<ItemsControl>("MoreTiles")!;
        tiles.Loaded += (_, _) => ShowChoice();
        tiles.PropertyChanged += (sender, change) =>
        {
            if (change.Property == ItemsControl.ItemsSourceProperty && tiles.IsLoaded)
            {
                _ = UiThread.InvokeAsync(ShowChoice, DispatcherPriority.Loaded);
            }
        };

        void ShowChoice()
        {
            if (tiles.IsEffectivelyVisible && tiles.ItemCount > 0)
            {
                tiles.BringIntoView();
            }
        }
    }
}
