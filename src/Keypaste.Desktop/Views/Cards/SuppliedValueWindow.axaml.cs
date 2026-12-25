using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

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
