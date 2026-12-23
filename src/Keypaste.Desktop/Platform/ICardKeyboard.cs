using Avalonia.Controls;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// How a card that comes up over another app takes the keyboard, knows whether it really has it, and gives it back. A window can be told
/// it is active while the system keeps the keyboard in the app in use, so what is typed at it lands there.
/// </summary>
internal interface ICardKeyboard
{
    /// <summary>Shows <paramref name="card"/> over the app in use, with the keyboard where the system lets it have it.</summary>
    void Show(Window card);

    /// <summary>Asks for the keyboard again for a card already up.</summary>
    void Take(Window card);

    /// <summary>Whether what is typed now lands in <paramref name="card"/>.</summary>
    bool Holds(Window card);

    /// <summary>The app or window in use, for <see cref="GiveBack"/>, or 0 when it is keypaste's or can't be told.</summary>
    nint InUse();

    /// <summary>Puts the keyboard back in <paramref name="earlier"/>, where closing the card alone would not.</summary>
    void GiveBack(nint earlier);
}
