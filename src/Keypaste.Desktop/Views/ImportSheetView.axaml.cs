using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Keypaste.Desktop.Views;

/// <summary>The import sheet; what it does is <see cref="ViewModels.ImportSheetViewModel"/>'s.</summary>
internal sealed partial class ImportSheetView : UserControl
{
    public ImportSheetView() => AvaloniaXamlLoader.Load(this);

    /// <summary>DESIGN's sheet opens with its first choice focused, so the keyboard is in the sheet, not under it.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not null)
        {
            Dispatcher.UIThread.Post(() => this.FindControl<RadioButton>("ImportKeePass")?.Focus(), DispatcherPriority.Background);
        }
    }
}
