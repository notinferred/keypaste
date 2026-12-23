using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>The computer's sleep and screen lock without the computer: a test says when each comes.</summary>
internal sealed class FakeSystemAway : ISystemAway
{
    public bool TellsSleep { get; set; } = true;

    public bool TellsScreenLock { get; set; } = true;

    /// <summary>How long this computer waits for keypaste before it sleeps, on <see cref="Clock"/>.</summary>
    internal TimeSpan Limit { get; } = TimeSpan.FromSeconds(4);

    internal ManualClock Clock { get; } = new();

    internal bool Started { get; private set; }

    internal bool Disposed { get; private set; }

    public event Func<Task>? Sleeping;

    public event Action? ScreenLocked;

    public void Start() => Started = true;

    /// <summary>Puts the computer to sleep.</summary>
    /// <param name="allowed">Told the moment keypaste lets it sleep.</param>
    /// <returns>Completes once it has.</returns>
    internal Task SleepAsync(Action? allowed = null) => BeforeSleep.FinishAsync(Sleeping, Limit, allowed ?? (() => { }), Clock);

    internal void LockScreen() => ScreenLocked?.Invoke();

    public void Dispose() => Disposed = true;
}
