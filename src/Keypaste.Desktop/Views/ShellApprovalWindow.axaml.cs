using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
