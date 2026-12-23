using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>A legal text the app carries, whole and scrollable, which Escape or Close dismisses.</summary>
internal sealed partial class LegalTextWindow : SheetWindow
{
    public LegalTextWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameSheet();
        this.FindControl<Button>("Dismiss")!.Click += (_, _) => Close();
        var text = this.FindControl<ScrollViewer>("LegalText")!;
        Opened += (_, _) => text.Focus();
    }
}
