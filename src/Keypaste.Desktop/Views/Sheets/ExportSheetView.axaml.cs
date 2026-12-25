using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>The export sheet; what it does is <see cref="ViewModels.Sheets.ExportSheetViewModel"/>'s.</summary>
internal sealed partial class ExportSheetView : UserControl
{
    public ExportSheetView() => AvaloniaXamlLoader.Load(this);

    /// <summary>The sheet opens with Export… focused, its one format having no choice to focus, so the keyboard is in the sheet, not under it.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not null)
        {
            Dispatcher.UIThread.Post(() => this.FindControl<Button>("ExportVault")?.Focus(), DispatcherPriority.Background);
        }
    }
}
