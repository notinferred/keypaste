using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class PairingWindow : PromptWindow
{
    public PairingWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal PairingWindow(PairingViewModel request)
        : this() => DataContext = request;
}
