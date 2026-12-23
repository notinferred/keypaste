using Keypaste.Core.Tests;
using Keypaste.Desktop.Platform;
using Xunit;

namespace Keypaste.Desktop.Tests.Platform;

/// <summary>Windows's session notices asked for at sign-in, before the service that sends them has started.</summary>
[Trait("Level", "Unit")]
public sealed class RetriedStartTests
{
    [Fact]
    public void A_start_the_system_was_not_ready_for_is_tried_again_and_never_counted_as_failed_meanwhile()
    {
        var clock = new ManualClock();
        var tries = 0;
        using var start = new RetriedStart(() => ++tries == 3, clock, act => act());
        Assert.Equal((1, false, false), (tries, start.Started, start.Failed));

        clock.Advance(RetriedStart.Waits[0]);
        clock.Advance(RetriedStart.Waits[1]);

        Assert.Equal((3, true, false), (tries, start.Started, start.Failed));
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public void One_that_never_starts_is_given_up_after_the_last_wait()
    {
        var clock = new ManualClock();
        var tries = 0;
        using var start = new RetriedStart(() => { tries++; return false; }, clock, act => act());

        foreach (var wait in RetriedStart.Waits)
        {
            Assert.False(start.Failed);
            clock.Advance(wait);
        }

        Assert.True(start.Failed);
        Assert.Equal((RetriedStart.Waits.Count + 1, 0), (tries, clock.PendingTimers));
    }

    [Fact]
    public void Quitting_tries_no_more()
    {
        var clock = new ManualClock();
        var tries = 0;
        var start = new RetriedStart(() => { tries++; return false; }, clock, act => act());

        start.Dispose();
        clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal((1, 0), (tries, clock.PendingTimers));
    }
}
