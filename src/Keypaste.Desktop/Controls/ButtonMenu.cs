using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The menu a view's button opens, a <see cref="MenuFlyout"/> as every menu is: it hides a shown value as it opens, and a form a choice opens takes the
/// keyboard once it closes.
/// </summary>
internal sealed class ButtonMenu : MenuFlyout
{
    public ButtonMenu()
    {
        Opening += (_, _) =>
        {
            RevealedValue.HideShown();

            // A reused presenter keeps the first list. Take the current choices on opening, never midway through a press.
            if (Popup.Child is MenuFlyoutPresenter presenter && ItemsSource is { } choices)
            {
                presenter.ItemsSource = choices;
            }
        };
        ShowInView.GiveTheKeyboardToWhatItOpens(this);
    }
}
