namespace Keypaste.Desktop.Platform;

/// <summary>A system that says neither.</summary>
internal sealed class NoSystemAway : ISystemAway
{
    public bool TellsSleep => false;

    public bool TellsScreenLock => false;

    public void Start()
    {
    }

    public event Func<Task>? Sleeping
    {
        add { }
        remove { }
    }

    public event Action? ScreenLocked
    {
        add { }
        remove { }
    }

    public void Dispose()
    {
    }
}
