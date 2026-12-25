using Avalonia.Threading;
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
    public Task Work_that_never_ends_holds_it_no_longer_than_the_limit() => HeadlessSession.On(() =>
    {
        var work = new TaskCompletionSource().Task;

        UiThread.RunUntil(work, TimeSpan.FromMilliseconds(1));

        Assert.False(work.IsCompleted);
    });
}
