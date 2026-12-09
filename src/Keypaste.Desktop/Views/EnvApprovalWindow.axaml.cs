using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

internal sealed partial class EnvApprovalWindow : PromptWindow
{
    public EnvApprovalWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal EnvApprovalWindow(EnvApprovalViewModel request)
        : this() => DataContext = request;
}
