using Avalonia.Controls;

namespace Keypaste.Desktop.Platform;

/// <summary>Covers what a window holds while it is out of sight, on a system that can bring it back with an old picture.</summary>
internal interface IWindowCover
{
    /// <summary>The system is about to hide every window of the app at once, which leaves each saying it shows.</summary>
    event Action? AppHiding;

    /// <summary>The system shows the app's windows again.</summary>
    event Action? AppReturned;

    /// <summary>A window came into sight or went out of it, as the system tells it.</summary>
    event Action? SightChanged;

    /// <summary>Whether the system says any of <paramref name="window"/> can be seen on the screen.</summary>
    bool IsInSight(Window window);

    /// <summary>Covers what <paramref name="window"/> holds, or uncovers it; asking twice changes nothing.</summary>
    void Cover(Window window, bool covered);
}
