using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
