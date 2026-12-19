using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
