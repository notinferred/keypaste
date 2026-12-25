using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
