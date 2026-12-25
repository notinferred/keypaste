using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class SaveValueWindow : PromptWindow
{
    public SaveValueWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal SaveValueWindow(SaveValueViewModel request)
        : this() => DataContext = request;
}
