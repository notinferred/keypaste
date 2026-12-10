using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;

namespace Keypaste.Desktop.Controls;

/// <summary>
/// Closes every open menu and popover when the person goes elsewhere in the ways Avalonia's own light dismiss can miss: the window it
/// opened from coming back in front after the popup held the keyboard, or keypaste going to the background.
/// </summary>
/// <remarks>
/// Avalonia's own light dismiss covers a click its window receives and the window it opened from losing focus. A popup that takes the
/// keyboard can itself become the window in front, as on macOS, and then the window it opened from neither loses focus when another app
/// is chosen nor is sure to receive the click that brings it back; these two signals are watched here for every popup that light-dismisses.
/// </remarks>
internal static class LightDismiss
{
    private static readonly Dictionary<Popup, Window> _open = [];
    private static bool _installed;

    /// <summary>Starts watching every popup that light-dismisses, once for the app's life.</summary>
    internal static void Install()
    {
        if (!_installed)
        {
            _installed = true;
            Popup.IsOpenProperty.Changed.AddClassHandler<Popup>(OnOpenChanged);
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
        foreach (var popup in _open.Keys.ToList())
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

    private static void OnOpenerActivated(object? sender, EventArgs e)
    {
        foreach (var (popup, window) in _open.ToList())
        {
            if (ReferenceEquals(window, sender))
            {
                popup.Close();
            }
        }
    }
}
