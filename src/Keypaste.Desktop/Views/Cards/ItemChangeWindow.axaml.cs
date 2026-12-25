using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
