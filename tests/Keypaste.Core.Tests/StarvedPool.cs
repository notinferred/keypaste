using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Runs code while this process's thread pool has no thread free, as on a busy runner, so a test shows what needs none.</summary>
internal static class StarvedPool
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    /// <summary>Caps the pool at its floor and holds every one of its threads until <paramref name="act"/> has run, on a thread of its own.</summary>
    internal static Task<T> RunAsync<T>(Func<T> act) =>
        Task.Factory.StartNew(
            () => WhileNoThreadIsFree(act),
            CancellationToken.None,
            TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach,
            TaskScheduler.Default);

    private static T WhileNoThreadIsFree<T>(Func<T> act)
    {
        ThreadPool.GetMinThreads(out var floor, out _);
        ThreadPool.GetMaxThreads(out var workers, out var completions);
        Assert.True(ThreadPool.SetMaxThreads(floor, completions), "the pool could not be capped");
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            for (var i = 0; i < floor; i++)
            {
                ThreadPool.UnsafeQueueUserWorkItem(_ => released.Task.Wait(), null);
            }

            var free = -1;
            Eventually.Holds(
                () =>
                {
                    ThreadPool.GetAvailableThreads(out free, out _);
                    return free == 0;
                },
                _wait,
                () => $"{free} of the pool's {floor} threads stayed free");
            return act();
        }
        finally
        {
            released.SetResult();
            ThreadPool.SetMaxThreads(workers, completions);
        }
    }
}
