using Avalonia.Markup.Xaml;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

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
