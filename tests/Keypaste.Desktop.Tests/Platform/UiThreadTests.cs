using Avalonia;
using Avalonia.Threading;
using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>Windows takes a suspend notice for as long as keypaste's handler runs, so the handler waits with the window's own work still running.</summary>
[Trait("Level", "UI")]
public sealed class UiThreadTests
{
    [Fact]
    public Task Work_that_needs_the_window_finishes_before_it_returns() => HeadlessSession.On(() =>
    {
        var onWindow = false;
        var work = Task.Run(async () => await Dispatcher.UIThread.InvokeAsync(() => onWindow = true));

        UiThread.RunUntil(work, TimeSpan.FromSeconds(20));

        Assert.True(onWindow && work.IsCompleted);
    });

    [Fact]
    public Task Work_a_caller_waits_for_is_done_on_the_windows_thread_before_the_caller_goes_on() => HeadlessSession.On(async () =>
    {
        var window = Environment.CurrentManagedThreadId;
        List<int> ran = [];

        await Task.Run(async () =>
        {
            await UiThread.InvokeAsync(() => ran.Add(Environment.CurrentManagedThreadId));
            await UiThread.InvokeAsync(async () =>
            {
                await Task.Yield();
                ran.Add(Environment.CurrentManagedThreadId);
            });
        });

        Assert.Equal([window, window], ran);
    });

    [Fact]
    public Task Work_that_never_ends_holds_it_no_longer_than_the_limit() => HeadlessSession.On(() =>
    {
        var work = new TaskCompletionSource().Task;

        UiThread.RunUntil(work, TimeSpan.FromMilliseconds(1));

        Assert.False(work.IsCompleted);
    });
}

/// <summary>A lock or another start of keypaste can come as a test's app has just gone.</summary>
/// <remarks>Alone in its collection, because a test beside it would put its own app up.</remarks>
[Collection(nameof(NoAppUp))]
[Trait("Level", "UI")]
public sealed class UiThreadWithNoAppTests
{
    [Fact]
    public async Task A_caller_goes_on_and_its_thread_does_not_become_the_windows()
    {
        await HeadlessSession.On(() => { });
        await Eventually.HoldsAsync(() => Application.Current is null, TimeSpan.FromSeconds(20), "the last test's app was still up");

        var claimed = await Task.Run(async () =>
        {
            await UiThread.InvokeAsync(() => { });
            await UiThread.InvokeAsync(() => Task.CompletedTask);
            return Dispatcher.FromThread(Thread.CurrentThread);
        }).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Null(claimed);
        Assert.Null(Application.Current);
    }
}

[CollectionDefinition(nameof(NoAppUp), DisableParallelization = true)]
public sealed class NoAppUp;
