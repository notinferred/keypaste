using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
