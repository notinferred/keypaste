using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class FileSealWindow : PromptWindow
{
    public FileSealWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal FileSealWindow(FileSealViewModel request)
        : this() => DataContext = request;
}
