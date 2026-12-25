using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class LoginChoiceWindow : PromptWindow
{
    public LoginChoiceWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal LoginChoiceWindow(LoginChoiceViewModel request)
        : this() => DataContext = request;
}
