using Avalonia.Markup.Xaml;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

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
