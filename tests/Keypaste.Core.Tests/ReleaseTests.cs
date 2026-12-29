using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The one way a value leaves its owner: recorded first, checked again as it is sent, and sent once.</summary>
[Trait("Level", "Unit")]
public sealed class ReleaseTests : IDisposable
{
    private static readonly ReleaseStop _stop = new(AuditMethod.VaultLocked, "locked", Recorded: true);

    private readonly SessionLifetime _lifetime = new();
    private int _given;

    public void Dispose() => _lifetime.Dispose();

    private Release Recorded()
    {
        var release = new Release(_lifetime, _lifetime.Waiting);
        release.Recorded(() => _given++, _ => _stop);
        return release;
    }

    [Fact]
    public void A_recorded_release_of_a_standing_unlock_takes_each_step_once_in_order()
    {
        var release = Recorded();
        Assert.False(release.AwaitsHandOver);

        Assert.Null(release.Start());
        Assert.Equal((true, 0), (release.AwaitsHandOver, _given));

        Assert.Null(release.HandOver());
        Assert.Equal((false, 1), (release.AwaitsHandOver, _given));
        Assert.Throws<InvalidOperationException>(() => release.HandOver());
        Assert.Equal(1, _given);
    }

    [Fact]
    public void A_value_is_never_handed_over_before_it_was_sent() =>
        Assert.Throws<InvalidOperationException>(() => Recorded().HandOver());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_lock_or_a_reload_once_the_bridge_has_it_stops_the_agent_getting_it(bool reload)
    {
        var release = Recorded();
        Assert.Null(release.Start());
        End(reload);

        Assert.Same(_stop, release.HandOver());
        Assert.Throws<InvalidOperationException>(() => release.HandOver());
        Assert.Equal(0, _given);
    }

    [Fact]
    public void A_release_nobody_recorded_never_starts() =>
        Assert.Throws<InvalidOperationException>(() => new Release(_lifetime, _lifetime.Waiting).Start());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_lock_or_a_reload_after_the_line_stops_it_for_good(bool reload)
    {
        var release = Recorded();
        End(reload);

        Assert.Same(_stop, release.Start());
        Assert.Throws<InvalidOperationException>(() => release.Start());
        Assert.False(release.AwaitsHandOver);
        Assert.Equal(0, _given);
    }

    private void End(bool reload)
    {
        if (reload)
        {
            _lifetime.Withdraw();
        }
        else
        {
            _lifetime.End();
        }
    }
}
