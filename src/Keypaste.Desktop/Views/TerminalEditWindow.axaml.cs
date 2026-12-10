using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class TerminalEditWindow : PromptWindow
{
    public TerminalEditWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal TerminalEditWindow(TerminalEditViewModel request)
        : this() => DataContext = request;
}
