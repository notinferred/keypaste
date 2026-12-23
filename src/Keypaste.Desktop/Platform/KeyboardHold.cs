using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Whether what is typed lands in a window, kept as it changes, so a box for a secret in it looks ready only then (THREATS.md T-7). The
/// window's own word is not enough: a window can be told it is active while the system keeps the keyboard in the app in use, and is told
/// nothing more once it is given it. The window carries the answer to its boxes as <see cref="IsElsewhereProperty"/>, which only changes
/// how they look: the one with the focus keeps it, so a key that does come is typed.
/// </summary>
internal sealed class KeyboardHold
{
    /// <summary>How soon a window told it is active is looked at again while the keyboard is elsewhere.</summary>
    internal static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(50);

    /// <summary>How soon it is looked at again once <see cref="Settled"/> has passed, for a system that keeps the keyboard elsewhere for good.</summary>
    internal static readonly TimeSpan SlowPoll = TimeSpan.FromSeconds(1);

    /// <summary>How long after a window is told it is active the keyboard usually follows.</summary>
    internal static readonly TimeSpan Settled = TimeSpan.FromSeconds(3);

    /// <summary>Whether what is typed lands somewhere other than the window, which a box styled <c>awaits-keyboard</c> shows; never in a window nothing keeps this for.</summary>
    public static readonly AttachedProperty<bool> IsElsewhereProperty =
        AvaloniaProperty.RegisterAttached<KeyboardHold, StyledElement, bool>("IsElsewhere", inherits: true);

    private readonly Window _window;
    private readonly Func<IWindowKeyboard> _keyboard;
    private readonly TimeProvider _clock;
    private ITimer? _again;
    private long _activeSince;
    private bool _byKey;

    /// <param name="window">The window, not yet shown.</param>
    /// <param name="keyboard">How this system says who has the keyboard.</param>
    /// <param name="clock">The clock the looks are timed by.</param>
    internal KeyboardHold(Window window, Func<IWindowKeyboard> keyboard, TimeProvider clock)
    {
        (_window, _keyboard, _clock) = (window, keyboard, clock);
        SetIsElsewhere(window, true);

        // Its Activated comes before it says it is active.
        window.PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowBase.IsActiveProperty)
            {
                _activeSince = _clock.GetTimestamp();
                _byKey &= _window.IsActive;
                Look();
            }
        };

        // Raised as the keyboard leaves even a window never told it was active.
        window.Deactivated += (_, _) =>
        {
            _byKey = false;
            Look();
        };
        window.Closed += (_, _) => Rest();

        // A key is a reason to look now, and on a system that may never say who has the keyboard it is the answer.
        window.AddHandler(InputElement.KeyDownEvent, (_, _) => LookAtKey(), RoutingStrategies.Tunnel);
        window.AddHandler(InputElement.TextInputEvent, (_, _) => LookAtKey(), RoutingStrategies.Tunnel);
    }

    /// <summary>Raised on the UI thread as the window is given the keyboard, and as it loses it.</summary>
    internal event EventHandler? Changed;

    /// <summary>Whether what is typed lands in the window, as last looked at.</summary>
    internal bool IsHeld { get; private set; }

    public static bool GetIsElsewhere(StyledElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.GetValue(IsElsewhereProperty);
    }

    public static void SetIsElsewhere(StyledElement element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsElsewhereProperty, value);
    }

    /// <summary>Looks now, and as often again as when the window was just told it is active, for a press the keyboard usually follows.</summary>
    /// <returns>Whether what is typed lands in the window.</returns>
    internal bool LookOften()
    {
        _activeSince = _clock.GetTimestamp();
        return Look();
    }

    /// <summary>Looks now at who has the keyboard.</summary>
    /// <returns>Whether what is typed lands in the window.</returns>
    internal bool Look()
    {
        Rest();
        var held = _byKey || (_window.IsActive && _keyboard().Holds(_window));

        if (!held && _window.IsActive)
        {
            _again = _clock.CreateTimer(_ => UiThread.PostAfterInput(() => Look()), null, _clock.GetElapsedTime(_activeSince) < Settled ? Poll : SlowPoll, Timeout.InfiniteTimeSpan);
        }

        if (held != IsHeld)
        {
            IsHeld = held;
            SetIsElsewhere(_window, !held);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return held;
    }

    private void LookAtKey()
    {
        _byKey = _keyboard().KeysProveIt;
        Look();
    }

    private void Rest()
    {
        _again?.Dispose();
        _again = null;
    }
}
