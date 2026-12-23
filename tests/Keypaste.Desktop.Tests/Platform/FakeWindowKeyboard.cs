using Avalonia.Controls;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>A system that gives the keyboard or keeps it, while the window is told it is active either way.</summary>
internal sealed class FakeWindowKeyboard : IWindowKeyboard
{
    internal bool Gives { get; set; } = true;

    internal nint App { get; set; }

    internal nint GivenTo { get; private set; }

    internal int Taken { get; private set; }

    public void Show(Window card)
    {
        card.Show();
        Take(card);
    }

    public void Take(Window card)
    {
        Taken++;
        card.Activate();
    }

    public bool Holds(Window window) => Gives && window.IsActive;

    public nint InUse() => App;

    public void GiveBack(nint earlier) => GivenTo = earlier;
}
