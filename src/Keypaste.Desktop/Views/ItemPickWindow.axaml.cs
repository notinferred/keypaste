using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class ItemPickWindow : PromptWindow
{
    public ItemPickWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal ItemPickWindow(ItemPickViewModel request)
        : this() => DataContext = request;
}
