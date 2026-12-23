using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.ViewModels.Sheets;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>Uninstall keypaste…'s list, removal and unfinished stages, in Uninstall keypaste…'s dialog.</summary>
internal sealed partial class ComputerRemovalForms : UserControl
{
    public ComputerRemovalForms()
    {
        AvaloniaXamlLoader.Load(this);
        OpenAddress = address =>
        {
            if (TopLevel.GetTopLevel(this) is { } top)
            {
                _ = new PlatformWebLauncher(top).OpenAsync(address);
            }
        };
        this.FindControl<Button>("RemovalGuide")!.Click += (_, _) => OpenAddress(ComputerRemovalViewModel.Guide);
    }

    /// <summary>Opens an address in the browser.</summary>
    internal Action<Uri> OpenAddress { get; set; }
}
