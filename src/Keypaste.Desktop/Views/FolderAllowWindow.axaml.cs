using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class FolderAllowWindow : PromptWindow
{
    public FolderAllowWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal FolderAllowWindow(FolderAllowViewModel request)
        : this() => DataContext = request;
}
