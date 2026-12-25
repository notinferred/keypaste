using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class RunApprovalWindow : PromptWindow
{
    public RunApprovalWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal RunApprovalWindow(RunApprovalViewModel request)
        : this() => DataContext = request;
}
