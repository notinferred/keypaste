using Avalonia;
using Avalonia.Threading;

namespace Keypaste.Desktop.Platform;

/// <summary>
/// The running app's UI thread, for code on any thread: <c>Dispatcher.UIThread</c>, read while no
/// app is set up, makes its reader the UI thread, and the running app's own dispatcher cannot.
/// </summary>
/// <remarks>
/// The shipped app is set up before anything here runs and stays set up. Only a headless session
/// has no app, between its dispatches, and what is posted there has no window to reach.
/// </remarks>
internal static class UiThread
{
    /// <summary>Whether the caller is on the running app's UI thread.</summary>
    internal static bool IsCurrent => Application.Current?.CheckAccess() == true;

    /// <summary>Runs <paramref name="action"/> on the running app's UI thread, later.</summary>
    internal static void Post(Action action) => Application.Current?.Dispatcher.Post(action);

    /// <summary>Runs <paramref name="action"/> on the running app's UI thread once every key and press already waiting there is handled.</summary>
    internal static void PostAfterInput(Action action) => Application.Current?.Dispatcher.Post(action, DispatcherPriority.Background);

    /// <summary>Runs <paramref name="action"/> on the running app's UI thread, for a caller that waits for it.</summary>
    /// <returns>Done once it has run, and at once with no app, whose window there is then nothing to do for.</returns>
    internal static Task InvokeAsync(Action action, DispatcherPriority priority = default) =>
        Application.Current?.Dispatcher.InvokeAsync(action, priority).GetTask() ?? Task.CompletedTask;

    /// <summary>Runs <paramref name="work"/> on the running app's UI thread, for a caller that waits for all of it.</summary>
    /// <returns>Done once the work is, and at once with no app, whose window there is then nothing to do for.</returns>
    internal static Task InvokeAsync(Func<Task> work, DispatcherPriority priority = default) =>
        Application.Current?.Dispatcher.InvokeAsync(work, priority) ?? Task.CompletedTask;

    /// <summary>
    /// Keeps the UI thread at its own work until <paramref name="work"/> is done or <paramref name="limit"/> passes, for a caller there that must
    /// not return before then and whose work needs the thread.
    /// </summary>
    internal static void RunUntil(Task work, TimeSpan limit)
    {
        ArgumentNullException.ThrowIfNull(work);

        if (work.IsCompleted || !IsCurrent)
        {
            return;
        }

        var dispatcher = Application.Current!.Dispatcher;
        var frame = new DispatcherFrame();
        _ = StopAsync();
        dispatcher.PushFrame(frame);

        async Task StopAsync()
        {
            await work.WaitAsync(limit).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

            // From a job on the thread itself: Windows's loop sleeps through a frame ended elsewhere until its next message.
            dispatcher.Post(() => frame.Continue = false, DispatcherPriority.Send);
        }
    }

    /// <summary>Throws off the running app's UI thread.</summary>
    internal static void VerifyAccess() => Application.Current?.VerifyAccess();
}
