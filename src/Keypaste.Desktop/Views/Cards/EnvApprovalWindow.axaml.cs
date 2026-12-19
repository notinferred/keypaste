using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
