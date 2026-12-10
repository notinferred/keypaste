using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class ItemChangeWindow : PromptWindow
{
    public ItemChangeWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal ItemChangeWindow(ItemChangeViewModel request)
        : this() => DataContext = request;
}
