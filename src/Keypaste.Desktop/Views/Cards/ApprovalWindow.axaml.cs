using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
