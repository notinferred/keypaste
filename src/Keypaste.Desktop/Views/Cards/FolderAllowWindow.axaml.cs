using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
