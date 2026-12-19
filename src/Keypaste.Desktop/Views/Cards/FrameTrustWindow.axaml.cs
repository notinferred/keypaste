using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class FrameTrustWindow : PromptWindow
{
    public FrameTrustWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal FrameTrustWindow(FrameTrustViewModel request)
        : this() => DataContext = request;
}
