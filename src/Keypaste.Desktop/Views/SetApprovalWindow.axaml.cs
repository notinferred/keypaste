using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
