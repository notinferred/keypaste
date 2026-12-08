using Keypaste.Core.Tests;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// A tool call that arrives while the handshake is still being processed waits for it instead of
/// being told the client never introduced itself.
/// </summary>
/// <remarks>
/// <para>
/// The ordering this exists for cannot be produced in process. Every test here drives a real
/// <c>McpClient</c>, which performs the handshake and waits for its response, so the message that
/// overtakes it never can — which is exactly why the defect reached a release runner twice and was
/// once written off as a client-ordering requirement in <c>verify-mcp-stdio.sh</c>'s comments.
/// </para>
/// <para>
/// So what is tested is the waiting, through a predicate that flips the way <c>ClientInfo</c> does.
/// Delete the loop in <see cref="McpAudit.AwaitCompletionAsync"/> and the first test here goes red;
/// the second says the budget still runs out, which is what keeps a client that sent nothing
/// refused rather than waited for forever.
/// </para>
/// </remarks>
[Trait("Level", "Unit")]
public sealed class HandshakeGraceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Waits on a clock that moves only by polls, so what is asserted is how far it moved, never how long the runner took.</summary>
    private static async Task<bool> WaitedAsync(ManualClock clock, Func<bool> complete, TimeSpan grace, CancellationToken cancellationToken)
    {
        var waiting = McpAudit.AwaitCompletionAsync(complete, grace, clock, cancellationToken).AsTask();

        while (!waiting.IsCompleted)
        {
            await Eventually.HoldsAsync(
                () => waiting.IsCompleted || clock.PendingTimers > 0,
                TimeSpan.FromSeconds(10),
                "the wait neither finished nor set a timer to poll again");

            if (!waiting.IsCompleted)
            {
                clock.Advance(McpAudit.HandshakePoll);
            }
        }

        return await waiting;
    }

    [Fact]
    public async Task AnIdentityThatArrivesLate_IsWaitedFor()
    {
        var clock = new ManualClock();
        var asked = 0;

        var complete = await WaitedAsync(clock, () => ++asked >= 3, McpAudit.HandshakeGrace, Token);

        Assert.True(complete);
        Assert.Equal(3, asked);
        Assert.Equal(McpAudit.HandshakePoll * 2, clock.GetElapsedTime(0));
    }

    [Fact]
    public async Task AnIdentityThatNeverArrives_StillRefuses()
    {
        var clock = new ManualClock();
        var grace = TimeSpan.FromMilliseconds(120);

        var complete = await WaitedAsync(clock, () => false, grace, Token);

        Assert.False(complete);

        // It waited rather than returning at once, and it stopped once the budget ran out rather than waiting on.
        var elapsed = clock.GetElapsedTime(0);
        Assert.True(elapsed >= grace, $"gave up after {elapsed.TotalMilliseconds}ms of a {grace.TotalMilliseconds}ms budget");
        Assert.True(elapsed < grace + McpAudit.HandshakePoll, $"waited {elapsed.TotalMilliseconds}ms, past its {grace.TotalMilliseconds}ms budget");
    }

    // #67: timed on the wall clock, this failed on a slow Windows runner that took a second to run code that never waits.
    [Fact]
    public async Task AnIdentityAlreadyKnown_CostsNoWait()
    {
        var clock = new ManualClock();
        var asked = 0;

        var waiting = McpAudit.AwaitCompletionAsync(() => ++asked > 0, McpAudit.HandshakeGrace, clock, Token).AsTask();

        Assert.True(waiting.IsCompleted, "the ordinary call waited for a clock that never moves");
        Assert.True(await waiting);
        Assert.Equal(1, asked);
        Assert.Equal(0, clock.PendingTimers);
    }

    [Fact]
    public async Task ACallerThatGivesUp_GetsTheAnswerSoFarRatherThanAnException()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var complete = await McpAudit.AwaitCompletionAsync(
            () => false,
            McpAudit.HandshakeGrace,
            new ManualClock(),
            cancelled.Token);

        Assert.False(complete);
    }
}
