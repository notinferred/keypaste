using Avalonia.Markup.Xaml;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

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
