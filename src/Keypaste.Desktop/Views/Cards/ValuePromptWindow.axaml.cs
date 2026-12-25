using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
