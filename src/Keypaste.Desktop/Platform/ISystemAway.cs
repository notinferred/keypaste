namespace Keypaste.Desktop.Platform;

/// <summary>The computer's own word that nobody is at it any more: it is going to sleep, or its screen locked.</summary>
/// <remarks>Both events come on the UI thread.</remarks>
internal interface ISystemAway : IDisposable
{
    /// <summary>Whether this system says that it is going to sleep; true while it has not answered yet.</summary>
    bool TellsSleep { get; }

    /// <summary>Whether this system says that its screen locked; true while it has not answered yet.</summary>
    bool TellsScreenLock { get; }

    /// <summary>Starts listening; called once, on the UI thread, after both events have their handlers.</summary>
    void Start();

    /// <summary>
    /// The computer is going to sleep. Its one handler returns what must be finished first, which a system that lets an app hold off sleep
    /// waits for, within what that system allows.
    /// </summary>
    event Func<Task>? Sleeping;

    /// <summary>The screen locked.</summary>
    event Action? ScreenLocked;
}
