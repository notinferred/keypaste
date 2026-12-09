using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
