using Avalonia.Markup.Xaml;
using Keypaste.App.ViewModels;

namespace Keypaste.App.Views;

internal sealed partial class SuppliedValueWindow : PromptWindow
{
    public SuppliedValueWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal SuppliedValueWindow(SuppliedValueViewModel request)
        : this() => DataContext = request;
}
