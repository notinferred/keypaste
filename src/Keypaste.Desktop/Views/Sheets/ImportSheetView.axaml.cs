using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Keypaste.Desktop.ViewModels.Sheets;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>The import sheet; what it does is <see cref="ViewModels.Sheets.ImportSheetViewModel"/>'s.</summary>
internal sealed partial class ImportSheetView : UserControl
{
    public ImportSheetView() => AvaloniaXamlLoader.Load(this);

    /// <summary>DESIGN's sheet opens with its choice focused, the project where that is the only one, so the keyboard is in the sheet, not under it.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is ImportSheetViewModel sheet)
        {
            Dispatcher.UIThread.Post(() => this.FindControl<Control>(!sheet.ChoosesFile ? "ImportProject" : sheet.IsDotEnv ? "ImportDotEnv" : "ImportKeePass")?.Focus(), DispatcherPriority.Background);
        }
    }
}
