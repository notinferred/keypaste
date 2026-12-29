using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The one way a value leaves its owner: recorded first, checked again as it is sent, and sent once.</summary>
[Trait("Level", "Unit")]
public sealed class ReleaseTests : IDisposable
{
    private readonly List<AuditRecord> _unsent = [];
    private readonly SessionLifetime _lifetime = new();
    private int _given;

    public void Dispose() => _lifetime.Dispose();

    private Release Recorded()
    {
        var release = new Release(_lifetime, _lifetime.Waiting);
        Record(release, endsSent: false);
        return release;
    }

    private void Record(Release release, bool endsSent) => release.Recorded(
        new RequestRecorder(static () => null),
        () => _given++,
        (method, reason) =>
        {
            _unsent.Add(new AuditRecord { Tool = AuditTools.Credential, Client = AuditClient.UnnamedAgent, Decision = AuditDecision.Denied, Method = method, Reason = reason });
            return _unsent[^1];
        },
        endsSent);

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

        AssertStopped(release.HandOver(), reload, "the agent was given this");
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

        AssertStopped(release.Start(), reload, "this was sent");
        Assert.Throws<InvalidOperationException>(() => release.Start());
        Assert.False(release.AwaitsHandOver);
        Assert.Equal(0, _given);
    }

    /// <summary>A browser's release has no second step: it is given as it is sent.</summary>
    [Fact]
    public void One_that_ends_as_it_is_sent_is_given_then_and_never_handed_over()
    {
        var release = new Release(_lifetime, _lifetime.Waiting);
        Record(release, endsSent: true);

        Assert.Null(release.Start());
        Assert.Equal((false, 1), (release.AwaitsHandOver, _given));
        Assert.Throws<InvalidOperationException>(() => release.HandOver());
        Assert.Throws<InvalidOperationException>(() => release.Start());
        Assert.Equal(1, _given);
    }

    /// <summary>A password held in memory until used is on no line, so stopping it as it is sent writes none either.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void One_held_unrecorded_is_checked_as_it_is_sent_and_writes_no_line(bool stops)
    {
        var release = new Release(_lifetime, _lifetime.Waiting);
        release.HeldUnrecorded();

        if (stops)
        {
            _lifetime.End();
        }

        Assert.Equal(stops ? new ReleaseStop(AuditMethod.VaultLocked, "the vault was locked before this was sent", Recorded: false) : null, release.Start());
        Assert.Throws<InvalidOperationException>(() => release.HandOver());
        Assert.Empty(_unsent);
    }

    /// <summary>A reply that gives a value and carries no release has no bytes to send; the listener's own tests hold the same for one value, a fill and a code.</summary>
    [Fact]
    public void A_reply_that_gives_a_value_without_a_release_is_never_encoded()
    {
        const string value = "never-sent";
        var set = new SetReply { Decision = AuditDecision.Granted, Method = AuditMethod.Prompt, Reason = "ok", Fields = [new SetField { Entry = "env/dev/KEY", Field = "password", Value = value }] };
        var run = new RunReply(EnvResolved.Released("acme", [new EnvVariable("KEY", value)]), AuditMethod.Prompt, "ok");
        var asked = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "ok") { Outcome = ValueOutcome.Released, Value = value };
        var generated = new BrowserGenerateReply(BrowserOutcome.Done, string.Empty) { Password = value };

        Assert.Throws<InvalidOperationException>(() => ApproverProtocol.Outgoing.Of(set));
        Assert.Throws<InvalidOperationException>(() => ApproverProtocol.Outgoing.Of(run));
        Assert.Throws<InvalidOperationException>(() => ApproverProtocol.Outgoing.Of(asked));
        Assert.Throws<InvalidOperationException>(() => ApproverProtocol.Outgoing.Of(generated));
    }

    /// <summary>A value of one open vault asked for through another's unlock needs both, and says which stopped it.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void One_asked_through_another_unlock_needs_both(bool its, bool reload)
    {
        using var asked = new SessionLifetime();
        var release = new Release(_lifetime, _lifetime.Waiting) { Through = (asked, asked.Waiting) };
        Record(release, endsSent: true);
        Assert.True(release.Stands);
        var stopping = its ? _lifetime : asked;

        if (reload)
        {
            stopping.Withdraw();
        }
        else
        {
            stopping.End();
        }

        AssertStopped(release.Start(), reload, "this was sent");
        Assert.Equal(0, _given);
    }

    /// <summary>It says why, writes the one line that says so, and says when that line was not written.</summary>
    private void AssertStopped(ReleaseStop? stop, bool reload, string before)
    {
        var (method, reason) = reload ? (AuditMethod.VaultChanged, $"the vault was reloaded from its file before {before}") : (AuditMethod.VaultLocked, $"the vault was locked before {before}");
        Assert.Equal(new ReleaseStop(method, reason, Recorded: false), stop);
        Assert.Equal((method, reason), (Assert.Single(_unsent).Method, _unsent[0].Reason));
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
