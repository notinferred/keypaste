using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Keypaste.Desktop.ViewModels.Cards;

namespace Keypaste.Desktop.Views.Cards;

internal sealed partial class SaveNoticeWindow : PromptWindow
{
    public SaveNoticeWindow()
    {
        AvaloniaXamlLoader.Load(this);
        FrameCard();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && DataContext is SaveNoticeViewModel notice)
            {
                notice.DismissCommand.Execute(null);
                e.Handled = true;
            }
        };
    }

    internal SaveNoticeWindow(SaveNoticeViewModel notice)
        : this() => DataContext = notice;
}
