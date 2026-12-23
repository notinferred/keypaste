using Avalonia.Controls;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// Whether a window really has the keyboard, and how a card that comes up over another app takes it and gives it back. A window can be told
/// it is active while the system keeps the keyboard in the app in use, so what is typed at it lands there.
/// </summary>
internal interface IWindowKeyboard
{
    /// <summary>Shows <paramref name="card"/> over the app in use, with the keyboard where the system lets it have it.</summary>
    void Show(Window card);

    /// <summary>Asks for the keyboard again for a card already up.</summary>
    void Take(Window card);

    /// <summary>Whether what is typed now lands in <paramref name="window"/>, any window of keypaste's.</summary>
    bool Holds(Window window);

    /// <summary>The app or window in use, for <see cref="GiveBack"/>, or 0 when it is keypaste's or can't be told.</summary>
    nint InUse();

    /// <summary>Puts the keyboard back in <paramref name="earlier"/>, where closing the card alone would not.</summary>
    void GiveBack(nint earlier);
}
