using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class ValuePromptWindow : PromptWindow
{
    public ValuePromptWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal ValuePromptWindow(ValuePromptViewModel request)
        : this() => DataContext = request;
}
