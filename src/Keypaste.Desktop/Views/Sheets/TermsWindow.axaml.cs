using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Keypaste.Desktop.Views.Sheets;

/// <summary>The terms of use the app carries, whole and scrollable, which Escape or Close dismisses.</summary>
internal sealed partial class TermsWindow : SheetWindow
{
    public TermsWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameSheet();
        this.FindControl<Button>("Dismiss")!.Click += (_, _) => Close();
        var text = this.FindControl<ScrollViewer>("TermsText")!;
        Opened += (_, _) => text.Focus();
    }
}
