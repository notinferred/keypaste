using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
