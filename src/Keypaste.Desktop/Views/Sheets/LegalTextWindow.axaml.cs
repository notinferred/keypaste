using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.Platform;
using Keypaste.Desktop.Terms;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>A legal text the app carries, whole and scrollable, with where it is published for one that is; Escape or Close dismisses it.</summary>
internal sealed partial class LegalTextWindow : SheetWindow
{
    public LegalTextWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameSheet();
        OpenAddress = address => _ = new PlatformWebLauncher(this).OpenAsync(address);
        this.FindControl<Button>("OpenOnline")!.Click += (_, _) =>
        {
            if (DataContext is LegalText { Published: { } address })
            {
                OpenAddress(address);
            }
        };
        this.FindControl<Button>("Dismiss")!.Click += (_, _) => Close();
        var text = this.FindControl<ScrollViewer>("LegalText")!;
        Opened += (_, _) => text.Focus();
    }

    /// <summary>Opens an address in the browser.</summary>
    internal Action<Uri> OpenAddress { get; set; }
}
