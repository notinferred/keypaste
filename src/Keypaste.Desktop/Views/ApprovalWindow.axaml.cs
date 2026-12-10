using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class ApprovalWindow : PromptWindow
{
    public ApprovalWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal ApprovalWindow(ApprovalViewModel request)
        : this() => DataContext = request;
}
