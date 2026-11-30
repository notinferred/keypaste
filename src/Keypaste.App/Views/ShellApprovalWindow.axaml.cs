using Avalonia.Markup.Xaml;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

internal sealed partial class ShellApprovalWindow : PromptWindow
{
    public ShellApprovalWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal ShellApprovalWindow(ShellApprovalViewModel request)
        : this() => DataContext = request;
}
