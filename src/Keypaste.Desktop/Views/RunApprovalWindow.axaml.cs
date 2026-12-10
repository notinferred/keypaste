using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
