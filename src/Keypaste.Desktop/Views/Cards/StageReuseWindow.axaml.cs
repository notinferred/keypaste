using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class StageReuseWindow : PromptWindow
{
    public StageReuseWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal StageReuseWindow(StageReuseViewModel request)
        : this() => DataContext = request;
}
