using Avalonia.Markup.Xaml;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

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
