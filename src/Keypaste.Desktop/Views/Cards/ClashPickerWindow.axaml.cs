using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class ClashPickerWindow : PromptWindow
{
    public ClashPickerWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal ClashPickerWindow(ClashPickerViewModel request)
        : this() => DataContext = request;
}
