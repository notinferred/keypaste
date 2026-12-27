using Avalonia.Controls;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>A system that gives the keyboard or keeps it, while the window is told it is active either way.</summary>
internal sealed class FakeWindowKeyboard : IWindowKeyboard
{
    internal bool Gives { get; set; } = true;

    internal nint App { get; set; }

    /// <summary>Whether the system's own prompt is in front.</summary>
    internal bool AsksSystem { get; set; }

    internal nint GivenTo { get; private set; }

    internal int Taken { get; private set; }

    public bool KeysProveIt { get; set; }

    /// <summary>What the card asked to be told as the person goes to another app.</summary>
    internal Action<nint>? CameInFront { get; private set; }

    public void Show(Window card, Action<nint> cameInFront)
    {
        CameInFront = cameInFront;
        card.Show();
        Take(card);
    }

    /// <summary>How many cards were shown with the keyboard left where it was.</summary>
    internal int Aside { get; private set; }

    public void ShowAside(Window card, Action<nint> cameInFront)
    {
        Aside++;
        CameInFront = cameInFront;
        card.ShowActivated = false;
        card.Show();
    }

    public void Take(Window card)
    {
        Taken++;
        card.Activate();
    }

    /// <summary>How often it was asked whether a window holds the keyboard.</summary>
    internal int Looks { get; private set; }

    public bool Holds(Window window)
    {
        Looks++;
        return Gives && window.IsActive;
    }

    public nint? InUse() => AsksSystem ? null : App;

    public void GiveBack(nint earlier) => GivenTo = earlier;
}
