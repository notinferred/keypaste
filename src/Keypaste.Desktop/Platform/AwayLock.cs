namespace Keypaste.Desktop.Platform;

/// <summary>Turns the computer going to sleep and its screen locking into a lock, for as long as Settings asks for each.</summary>
/// <remarks>
/// Both settings are read at the signal, so a switch turned in Settings holds from then on. What locking is comes from
/// the caller, which gives the lock every other way of locking makes.
/// </remarks>
internal sealed class AwayLock : IDisposable
{
    private readonly ISystemAway _system;
    private readonly Func<Task> _onSleep;
    private readonly Action _onScreenLock;

    /// <param name="system">What says the computer sleeps or its screen locked; this disposes it.</param>
    /// <param name="onSleep">What to do as the computer goes to sleep, complete once it may.</param>
    /// <param name="onScreenLock">What to do when the screen locks.</param>
    /// <exception cref="ArgumentNullException">Any argument is null.</exception>
    internal AwayLock(ISystemAway system, Func<Task> onSleep, Action onScreenLock)
    {
        ArgumentNullException.ThrowIfNull(system);
        ArgumentNullException.ThrowIfNull(onSleep);
        ArgumentNullException.ThrowIfNull(onScreenLock);

        _system = system;
        _onSleep = onSleep;
        _onScreenLock = onScreenLock;
        _system.Sleeping += _onSleep;
        _system.ScreenLocked += _onScreenLock;
        _system.Start();
    }

    public void Dispose()
    {
        _system.Sleeping -= _onSleep;
        _system.ScreenLocked -= _onScreenLock;
        _system.Dispose();
    }
}
