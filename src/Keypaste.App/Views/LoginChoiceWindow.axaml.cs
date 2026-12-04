using Avalonia.Markup.Xaml;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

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
