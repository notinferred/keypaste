using System.Collections.Concurrent;
using Avalonia.Threading;
using Xunit;

namespace Keypaste.Desktop.Windows.Tests;

/// <summary>The app's Windows platform on the one STA thread it can start on, once per process, shared by the tests that need it.</summary>
internal static class AppUiThread
{
    private static readonly BlockingCollection<Action> _work = Start();

    /// <summary>Runs <paramref name="check"/> on the app's thread, delivering window messages until it ends.</summary>
    internal static async Task RunAsync(Func<Task> check)
    {
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() =>
        {
            try
            {
                var checking = check();
                using var ended = new CancellationTokenSource();
                _ = checking.ContinueWith(_ => ended.Cancel(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                Dispatcher.UIThread.MainLoop(ended.Token);
                checking.GetAwaiter().GetResult();
                finished.SetResult();
            }
            catch (Exception failure)
            {
                finished.SetException(failure);
            }
        });
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    private static BlockingCollection<Action> Start()
    {
        var work = new BlockingCollection<Action>();
        var ui = new Thread(() =>
        {
            Keypaste.Desktop.Program.BuildAvaloniaApp().SetupWithoutStarting();

            foreach (var item in work.GetConsumingEnumerable())
            {
                item();
            }
        })
        {
            IsBackground = true,
        };
        ui.SetApartmentState(ApartmentState.STA);
        ui.Start();
        return work;
    }
}
