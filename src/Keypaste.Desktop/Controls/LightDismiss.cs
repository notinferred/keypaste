using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Closes every open menu and popover when the person goes elsewhere in the ways Avalonia's own light dismiss can miss: the window it
/// opened from coming back in front after the popup held the keyboard, or keypaste going to the background.
/// </summary>
/// <remarks>
/// Avalonia's own light dismiss covers a click its window receives and the window it opened from losing focus. A popup that takes the
/// keyboard can itself become the window in front, as on macOS, and then the window it opened from neither loses focus when another app
/// is chosen nor is sure to receive the click that brings it back; these two signals are watched here for every popup that light-dismisses.
/// A third is watched for a combo box's list: the keyboard moving to anything else in its window, as a form's own focus does, which would
/// otherwise leave the keyboard behind a list still open over it, where its focus can't be seen.
/// A popup that stops light-dismissing while it is open, as a question does while its answer is saved, stays open through all of them.
/// </remarks>
internal static class LightDismiss
{
    private static readonly Dictionary<Popup, Window> _open = [];
    private static readonly HashSet<ComboBox> _openLists = [];
    private static bool _installed;

    /// <summary>Starts watching every popup that light-dismisses, once for the app's life.</summary>
    internal static void Install()
    {
        if (!_installed)
        {
            _installed = true;
            Popup.IsOpenProperty.Changed.AddClassHandler<Popup>(OnOpenChanged);
            ComboBox.IsDropDownOpenProperty.Changed.AddClassHandler<ComboBox>((box, change) =>
            {
                if (change.NewValue is true)
                {
                    _openLists.Add(box);
                }
                else
                {
                    _openLists.Remove(box);
                }
            });
            InputElement.GotFocusEvent.AddClassHandler<TopLevel>(OnWindowFocused, handledEventsToo: true);
            InputElement.PointerPressedEvent.AddClassHandler<PopupRoot>(OnShadowPressed);
        }
    }

    /// <summary>Closes them all as keypaste goes to the background, where the platform reports it.</summary>
    internal static void Follow(IActivatableLifetime app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.Deactivated += (_, e) =>
        {
            if (e.Kind == ActivationKind.Background)
            {
                CloseAll();
            }
        };
    }

    /// <summary>Closes every menu and popover open now, as keypaste going to the background does.</summary>
    internal static void CloseAll()
    {
        foreach (var popup in _open.Keys.Where(popup => popup.IsLightDismissEnabled).ToList())
        {
            popup.Close();
        }
    }

    private static void OnOpenChanged(Popup popup, AvaloniaPropertyChangedEventArgs change)
    {
        if (change.NewValue is true && popup.IsLightDismissEnabled && Opener(popup) is { } window && !_open.ContainsKey(popup))
        {
            _open[popup] = window;
            window.Activated += OnOpenerActivated;
        }
        else if (change.NewValue is false && _open.Remove(popup, out var opener) && !_open.ContainsValue(opener))
        {
            opener.Activated -= OnOpenerActivated;
        }
    }

    // The window a popup, or the popup it opened from, belongs to.
    private static Window? Opener(Popup popup)
    {
        var top = TopLevel.GetTopLevel(popup.PlacementTarget ?? popup);

        while (top is PopupRoot { Parent: Popup parent })
        {
            top = TopLevel.GetTopLevel(parent.PlacementTarget ?? parent);
        }

        return top as Window;
    }

    // A combo box's list closes once the keyboard is on anything in its window but the box and its items, which are its logical children
    // wherever the list draws them. The boxes are followed by their own open state, whenever and however their list opened.
    private static void OnWindowFocused(TopLevel window, FocusChangedEventArgs e)
    {
        if (e.Source is not Visual focused)
        {
            return;
        }

        foreach (var box in _openLists.ToList())
        {
            // A box gone from every window with its list open is let go, so it isn't kept alive here.
            if (TopLevel.GetTopLevel(box) is null)
            {
                _openLists.Remove(box);
            }
            else if (ReferenceEquals(TopLevel.GetTopLevel(box), window) && !ReferenceEquals(focused, box) && !box.IsVisualAncestorOf(focused)
                && !(focused is ILogical item && box.IsLogicalAncestorOf(item)))
            {
                box.IsDropDownOpen = false;
            }
        }
    }

    // The room round a menu for its shadow belongs to the menu's window, so a press there would otherwise reach nothing and leave it open.
    private static void OnShadowPressed(PopupRoot root, PointerPressedEventArgs e)
    {
        if (root.Parent is Popup { IsLightDismissEnabled: true, Child: { } box } popup && !new Rect(box.Bounds.Size).Contains(e.GetPosition(box)))
        {
            popup.Close();
        }
    }

    private static void OnOpenerActivated(object? sender, EventArgs e)
    {
        foreach (var (popup, window) in _open.ToList())
        {
            if (ReferenceEquals(window, sender) && popup.IsLightDismissEnabled)
            {
                popup.Close();
            }
        }
    }
}
