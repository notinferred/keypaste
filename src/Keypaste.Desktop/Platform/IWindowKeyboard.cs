using Avalonia.Controls;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Whether a window really has the keyboard, and how a card that comes up over another app takes it and gives it back. A window can be told
/// it is active while the system keeps the keyboard in the app in use, so what is typed at it lands there.
/// </summary>
internal interface IWindowKeyboard
{
    /// <summary>Whether a key that reaches a window shows it has the keyboard, even one never told it is active, as some window managers leave it.</summary>
    bool KeysProveIt { get; }

    /// <summary>Makes a card this can give the keyboard to, for a system where that is settled as the card is made.</summary>
    T Create<T>(Func<T> create)
        where T : Window
    {
        ArgumentNullException.ThrowIfNull(create);
        return create();
    }

    /// <summary>Shows <paramref name="card"/> over the app in use, with the keyboard where the system lets it have it.</summary>
    /// <param name="card">The card, not yet shown.</param>
    /// <param name="cameInFront">Called on the UI thread with each app the person goes to while the card is up, as <see cref="InUse"/> names it, where the system says so.</param>
    void Show(Window card, Action<nint> cameInFront);

    /// <summary>Shows <paramref name="card"/> over the app in use, which keeps the keyboard until the person clicks the card or asks for it.</summary>
    /// <param name="card">The card, not shown now.</param>
    /// <param name="cameInFront">As for <see cref="Show"/>.</param>
    void ShowAside(Window card, Action<nint> cameInFront);

    /// <summary>Asks for the keyboard again for a card already up.</summary>
    void Take(Window card);

    /// <summary>Whether what is typed now lands in <paramref name="window"/>, any window of keypaste's.</summary>
    bool Holds(Window window);

    /// <summary>The app or window in use, for <see cref="GiveBack"/>, 0 when it is keypaste's or can't be told, or null while the system's own prompt is in front, which is neither.</summary>
    nint? InUse();

    /// <summary>Puts the keyboard back in <paramref name="earlier"/>, where closing the card alone would not.</summary>
    void GiveBack(nint earlier);
}
