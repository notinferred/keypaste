using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class ValuePromptWindow : PromptWindow
{
    public ValuePromptWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
    }

    internal ValuePromptWindow(ValuePromptViewModel request)
        : this()
    {
        DataContext = request;

        // Each step asks something else in the same place, so a second press meant for the one before answers nothing.
        request.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ValuePromptViewModel.Step))
            {
                StartOver();
            }
        };
    }
}
