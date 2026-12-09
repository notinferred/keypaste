using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
