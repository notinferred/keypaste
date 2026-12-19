using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class SetApprovalWindow : PromptWindow
{
    public SetApprovalWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal SetApprovalWindow(SetApprovalViewModel request)
        : this() => DataContext = request;
}
