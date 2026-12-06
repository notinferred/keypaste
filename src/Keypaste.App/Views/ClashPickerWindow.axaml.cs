using Avalonia.Markup.Xaml;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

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
