using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace Keypaste.Desktop.Views;

/// <summary>The export sheet; what it does is <see cref="ViewModels.ExportSheetViewModel"/>'s.</summary>
internal sealed partial class ExportSheetView : UserControl
{
    public ExportSheetView() => AvaloniaXamlLoader.Load(this);

    /// <summary>DESIGN's sheet opens with its first choice focused, so the keyboard is in the sheet, not under it.</summary>
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is not null)
        {
            Dispatcher.UIThread.Post(() => this.FindControl<RadioButton>("ExportKeePass")?.Focus(), DispatcherPriority.Background);
        }
    }
}
