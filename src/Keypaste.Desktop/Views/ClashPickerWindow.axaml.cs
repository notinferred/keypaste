using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
