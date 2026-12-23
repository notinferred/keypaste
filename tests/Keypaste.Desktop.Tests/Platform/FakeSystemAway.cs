using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>The computer's sleep and screen lock without the computer: a test says when each comes.</summary>
internal sealed class FakeSystemAway : ISystemAway
{
    public bool TellsSleep { get; set; } = true;

    public bool TellsScreenLock { get; set; } = true;

    internal bool Started { get; private set; }

    internal bool Disposed { get; private set; }

    public event Action? Sleeping;

    public event Action? ScreenLocked;

    public void Start() => Started = true;

    internal void Sleep() => Sleeping?.Invoke();

    internal void LockScreen() => ScreenLocked?.Invoke();

    public void Dispose() => Disposed = true;
}
