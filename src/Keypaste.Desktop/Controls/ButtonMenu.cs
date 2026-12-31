using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Keypaste.Desktop.Theme.Tokens;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// The menu a view's button opens, a <see cref="MenuFlyout"/> as every menu is: it hides a shown value as it opens, and a form a choice opens takes the
/// keyboard once it closes. It starts on the choice in effect, where it marks one, and keeps against its button as the window zooms.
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

    /// <summary>How far from its button the menu opens, where its place needs another distance than every menu's.</summary>
    internal double Gap { get; set; } = double.NaN;

    /// <summary>What a screen reader says as it opens, or null for nothing more than its rows.</summary>
    internal string? Says { get; set; }

    protected override bool ShowAtCore(Control placementTarget, bool showAtPointer = false)
    {
        var shown = base.ShowAtCore(placementTarget, showAtPointer);

        // One that opens beside its button touches it.
        if (shown && !showAtPointer && Popover.OpensAboveOrBelow(Placement))
        {
            Popover.KeepAway(Popup, double.IsNaN(Gap) ? Token.Of<double>("KpMenuGap") : Gap);
        }

        // The base starts every menu on its first row, which would be lit beside the choice in effect.
        if (shown && Popup.Child is MenuFlyoutPresenter presenter)
        {
            presenter.GetRealizedContainers().OfType<MenuItem>().FirstOrDefault(row => row.IsChecked)?.Focus();
        }

        return shown;
    }

    protected override void OnOpening(CancelEventArgs args)
    {
        base.OnOpening(args);

        if (Popup.Child is { } menu)
        {
            AutomationProperties.SetName(menu, Says);
        }

        // A reused presenter keeps the first list. Take the current choices on opening, never midway through a press.
        if (Popup.Child is MenuFlyoutPresenter presenter && ItemsSource is { } choices)
        {
            presenter.ItemsSource = choices;
        }
    }
}
