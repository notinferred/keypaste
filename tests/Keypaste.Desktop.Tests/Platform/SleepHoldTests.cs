using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>Holding the computer awake until the lock is done: at most for the limit, and letting go only of the hold that sleep began with.</summary>
[Trait("Level", "Unit")]
public sealed class SleepHoldTests
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(4);

    [Fact]
    public async Task A_sleep_goes_ahead_once_the_lock_is_done()
    {
        using var hold = new SleepHold();
        using var first = new Hold();
        hold.Take(first);
        var locking = new TaskCompletionSource();

        var sleeping = hold.LetGoAfterAsync(() => locking.Task, _limit, new ManualClock());
        Assert.False(first.LetGo);
        locking.SetResult();
        await sleeping;

        Assert.True(first.LetGo);
    }

    [Fact]
    public async Task A_lock_that_takes_too_long_holds_the_computer_no_longer_than_the_limit()
    {
        using var hold = new SleepHold();
        using var first = new Hold();
        hold.Take(first);
        var clock = new ManualClock();

        var sleeping = hold.LetGoAfterAsync(() => new TaskCompletionSource().Task, _limit, clock);
        clock.Advance(_limit - TimeSpan.FromMilliseconds(1));
        Assert.False(first.LetGo);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await sleeping;

        Assert.True(first.LetGo);
    }

    [Fact]
    public async Task A_lock_that_finishes_after_the_wake_leaves_the_next_sleep_held()
    {
        using var hold = new SleepHold();
        using var first = new Hold();
        using var next = new Hold();
        hold.Take(first);
        var locking = new TaskCompletionSource();

        var sleeping = hold.LetGoAfterAsync(() => locking.Task, _limit, new ManualClock());
        hold.Take(next);
        locking.SetResult();
        await sleeping;

        Assert.Equal((true, false), (first.LetGo, next.LetGo));
    }

    [Fact]
    public void Quitting_lets_go_and_a_hold_that_arrives_after_it_is_not_kept()
    {
        var hold = new SleepHold();
        using var first = new Hold();
        using var late = new Hold();
        hold.Take(first);

        hold.Dispose();
        hold.Take(late);

        Assert.True(first.LetGo && late.LetGo);
    }

    private sealed class Hold : IDisposable
    {
        internal bool LetGo { get; private set; }

        public void Dispose() => LetGo = true;
    }
}
