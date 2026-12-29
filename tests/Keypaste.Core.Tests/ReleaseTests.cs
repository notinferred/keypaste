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
    private int _sent;

    public void Dispose() => _lifetime.Dispose();

    private Release Recorded()
    {
        var release = new Release(_lifetime, _lifetime.Waiting);
        release.Recorded(() => _sent++, () => _stop);
        return release;
    }

    [Fact]
    public void A_recorded_release_of_a_standing_unlock_is_sent_once()
    {
        var release = Recorded();

        Assert.Null(release.Start());
        Assert.Throws<InvalidOperationException>(() => release.Start());
        Assert.Equal(1, _sent);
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
        Assert.Equal(0, _sent);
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
