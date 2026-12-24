using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The menu a view's button opens, a <see cref="MenuFlyout"/> as every menu is: it hides a shown value as it opens, and a form a choice opens takes the
/// keyboard once it closes. It keeps against its button as the window zooms.
/// </summary>
internal sealed class ButtonMenu : MenuFlyout
{
    public ButtonMenu()
    {
        Opening += (_, _) => RevealedValue.HideShown();
        Opened += (_, _) =>
        {
            if (Target?.FindAncestorOfType<ListDetail>() is { } panes)
            {
                Popover.FollowResize(Popup, panes);
            }
        };

        ShowInView.GiveTheKeyboardToWhatItOpens(this);
    }

    /// <summary>How far under its button the menu opens.</summary>
    internal double Gap { get; set; }

    protected override void OnOpening(CancelEventArgs args)
    {
        base.OnOpening(args);

        // A reused presenter keeps the first list. Take the current choices on opening, never midway through a press.
        if (Popup.Child is MenuFlyoutPresenter presenter && ItemsSource is { } choices)
        {
            presenter.ItemsSource = choices;
        }

        // The gap is part of the page, so it grows with the zoom; Avalonia adds an offset as written.
        VerticalOffset = Gap * (Target is { } button && TopLevel.GetTopLevel(button) is { } window && button.TransformToVisual(window) is { } drawn ? drawn.M22 : 1);
    }
}
