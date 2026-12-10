using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels;

namespace Keypaste.Desktop.Views;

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
