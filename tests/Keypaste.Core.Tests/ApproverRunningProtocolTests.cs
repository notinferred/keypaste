using System.Text;
using Keypaste.Core.Ipc;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A run's starter telling the app about the program it started (D.19): its start and end round trip as kinds of their own, carry a
/// process and never a value, and a released set's listing rides on its reply, which an older reader ignores.
/// </summary>
[Trait("Level", "Unit")]
public sealed class ApproverRunningProtocolTests
{
    [Fact]
    public void A_start_and_an_end_round_trip_as_their_own_kinds()
    {
        var started = new RunStartedRequest("abc123", 4242, 1_732_900_000_123_456, "npm") { Vault = "/v", Session = "s" };
        var ended = new RunEndedRequest(4242, 1_732_900_000_123_456) { Vault = "/v", Session = "s" };

        Assert.Equal(ApproverMessageKind.RunStarted, ApproverProtocol.KindOf(ApproverProtocol.Encode(started)));
        Assert.Equal(ApproverMessageKind.RunEnded, ApproverProtocol.KindOf(ApproverProtocol.Encode(ended)));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(started), out RunStartedRequest? readStart));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(ended), out RunEndedRequest? readEnd));
        Assert.Equal(started, readStart);
        Assert.Equal(ended, readEnd);
        Assert.False(ApproverProtocol.TryDecode(ApproverProtocol.Encode(ended), out RunStartedRequest? _));
    }

    [Fact]
    public void A_start_is_written_in_wire_order_with_a_process_and_no_place_for_a_value()
    {
        Assert.Equal(
            """{"v":2,"kind":"run-started","vault":"/v","session":"s","listing":"abc","pid":77,"started":9,"program":"npm"}""",
            Encoding.UTF8.GetString(ApproverProtocol.Encode(new RunStartedRequest("abc", 77, 9, "npm") { Vault = "/v", Session = "s" })));
    }

    [Theory]
    [InlineData("""{"v":2,"kind":"run-started","vault":"/v","session":"s","listing":"abc","pid":1,"started":9,"program":"npm"}""")]
    [InlineData("""{"v":2,"kind":"run-started","vault":"/v","session":"s","listing":"","pid":77,"started":9,"program":"npm"}""")]
    [InlineData("""{"v":2,"kind":"run-started","vault":"/v","session":"s","listing":"abc","pid":77,"program":"npm"}""")]
    [InlineData("""{"v":2,"kind":"run-started","vault":"/v","session":"s","listing":"abc","pid":77,"started":"9","program":"npm"}""")]
    public void A_start_naming_no_usable_process_or_listing_is_refused(string frame) =>
        Assert.False(ApproverProtocol.TryDecode(Encoding.UTF8.GetBytes(frame), out RunStartedRequest? _));

    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "that process is not one the asking process started")]
    public void The_reply_round_trips(bool listed, string reason)
    {
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(new RunListedReply(listed, reason)), out RunListedReply? reply));
        Assert.Equal(new RunListedReply(listed, reason), reply);
    }

    [Fact]
    public void A_released_sets_listing_rides_on_its_reply_and_a_refusal_carries_none()
    {
        var released = new EnvReply(EnvResolved.Released("web", [new EnvVariable("TOKEN", "t")]), string.Empty) { Listing = "abc" };
        var run = new RunReply(EnvResolved.Released("web", [new EnvVariable("TOKEN", "t")]), Audit.AuditMethod.Prompt, string.Empty) { Listing = "def" };
        var refused = new RunReply(EnvResolved.Refused("web", EnvOutcome.Declined), Audit.AuditMethod.Prompt, "no") { Listing = "ghi" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(released), out EnvReply? env));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(run), out RunReply? agent));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(refused), out RunReply? denied));
        Assert.Equal("abc", env.Listing);
        Assert.Equal("def", agent.Listing);
        Assert.Null(denied.Listing);
    }

    /// <summary>An app older than the listing sends a reply without one, which reads as nothing to tell.</summary>
    [Fact]
    public void A_reply_without_a_listing_reads_as_none()
    {
        var older = new EnvReply(EnvResolved.Released("web", [new EnvVariable("TOKEN", "t")]), string.Empty);

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(older), out EnvReply? reply));
        Assert.Null(reply.Listing);
    }
}
