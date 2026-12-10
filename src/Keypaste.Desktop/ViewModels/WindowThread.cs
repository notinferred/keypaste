namespace Keypaste.Desktop.ViewModels;

/// <summary>Runs what a vault event asks of a screen on the thread the screen was built on, which a save off that thread raises events from.</summary>
internal sealed class WindowThread
{
    private readonly SynchronizationContext? _built = SynchronizationContext.Current;

    /// <summary>Runs <paramref name="action"/> now when on the screen's thread or when it has none, and posts it there otherwise.</summary>
    internal void Run(Action action)
    {
        if (_built is { } built && !ReferenceEquals(SynchronizationContext.Current, built))
        {
            built.Post(_ => action(), null);
        }
        else
        {
            action();
        }
    }
}
