using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
