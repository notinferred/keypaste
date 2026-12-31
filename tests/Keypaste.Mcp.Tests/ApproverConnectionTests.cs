using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Tests;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Mcp.Tests;

/// <summary>
/// The bridge's link to the approver, driven directly over a real named pipe.
/// </summary>
/// <remarks>
/// The concurrency refusal is asserted through a real MCP connection in
/// <see cref="ConcurrentRequestsTests"/>, because only a real client shows what the bridge does
/// with a second call. The SDK does not carry a client's cancellation through to the server's token,
/// so these tests drive cancellation and disconnection directly. They also check what the bridge
/// tells the approver about the program at the other end of its input.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ApproverConnectionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private const string _followUpEntry = "env/dev/FOLLOW_UP";

    private static readonly TimeSpan _promptly = TimeSpan.FromSeconds(10);

    private static readonly string _vault = Path.Combine(Path.GetTempPath(), "keypaste-connection-tests.kdbx");

    private static CredentialRequest Request(string entry = "env/dev/STRIPE_KEY") => new()
    {
        Entry = entry,
        Field = "password",
        Reason = "deploy the billing service to staging",
        Exposure = ["env/**"],
        ClientName = "claude-code",
    };

    /// <summary>
    /// Sends a second request on the same connection and waits for its answer, so anything the first exchange still had
    /// in flight has reached the approver ahead of it.
    /// </summary>
    private static async Task FollowUpAsync(ApproverConnection connection)
    {
        var (reply, outcome) = await connection.RequestAsync(Request(_followUpEntry), Token).AsTask().WaitAsync(_promptly, Token);

        Assert.Equal(ApproverOutcome.Answered, outcome);
        Assert.Equal(FakeApprover.Sentinel, reply?.Value);
    }

    /// <summary>The first request reached the approver once, and the follow-up is the only request after it.</summary>
    private static void AssertOnlyTheFollowUpCameAfter(FakeApprover approver)
    {
        // The approver keeps what it received in no order, so the entries are compared sorted.
        Assert.Equal([_followUpEntry, "env/dev/STRIPE_KEY"], approver.Received.Select(request => request.Entry).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_bridge_names_the_input_peer_only_on_Windows_and_Linux()
    {
        await using var approver = new FakeApprover();
        approver.StartApproving();
        var peer = new InputPeer(40, 1798659025281821, null);
        var lookedUp = false;
        await using var connection = new ApproverConnection(approver.PipeName, _vault)
        {
            Identity = () => new AttachClient("client", null, null),
            Asker = () =>
            {
                lookedUp = true;
                return peer;
            },
        };

        await FollowUpAsync(connection);

        var sent = Assert.Single(approver.Attached);
        var namesPeer = OperatingSystem.IsWindows() || OperatingSystem.IsLinux();
        Assert.Equal(namesPeer, lookedUp);
        Assert.Equal(namesPeer ? peer : null, sent.Asker);
    }

    /// <summary>The tests of withdrawn calls wait longer, so the wait an agent really gets is pinned here.</summary>
    [Fact]
    public async Task AWithdrawnCall_WaitsTwoSecondsForTheLockedAppsAnswer()
    {
        await using var connection = new ApproverConnection("keypaste-connection-tests", _vault);

        Assert.Equal(TimeSpan.FromSeconds(2), connection.WithdrawalBound);
    }

    /// <summary>
    /// A caller that gave up must not have its request sent a second time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A property guard rather than a reproduction, and worth saying which. A cancelled exchange
    /// once fell into the reconnect-and-retry path meant for an approver that had been
    /// restarted — and what stopped the re-send was only that reconnecting observed the same
    /// cancelled token and failed. Nothing named that, so a later change passing
    /// <c>CancellationToken.None</c> to the reconnect would have quietly turned an abandoned
    /// request into a prompt nobody was waiting for, raised on a fresh connection whose id scopes a
    /// different grant and a different cooldown.
    /// </para>
    /// <para>
    /// The connection is now finished explicitly instead: the request is withdrawn on it, the owner
    /// answers that and ends it, and the protocol has nothing to correlate a reply by, so reusing that
    /// stream is how one request's answer becomes another's.
    /// </para>
    /// </remarks>
    [Fact]
    public async Task ACancelledExchange_DoesNotSendTheRequestAgain()
    {
        await using var approver = new FakeApprover();
        approver.Hold = true;
        approver.StartApproving();

        await using var connection = new ApproverConnection(approver.PipeName, _vault);

        using var giveUp = new CancellationTokenSource();

        var call = connection.RequestAsync(Request(), giveUp.Token).AsTask();

        await approver.Entered.Task.WaitAsync(_promptly, Token);

        await giveUp.CancelAsync();

        var (reply, outcome) = await call.WaitAsync(_promptly, Token);

        // Withdrawn, and answered: the reply says the owner recorded the withdrawal, so the bridge does not.
        Assert.Equal(ApproverOutcome.Answered, outcome);
        Assert.NotNull(reply);
        Assert.Equal((AuditMethod.Cancelled, true), (reply.Method, reply.Recorded));
        Assert.Null(reply.Value);

        approver.Held.TrySetResult();
        await FollowUpAsync(connection);

        AssertOnlyTheFollowUpCameAfter(approver);
    }

    [Fact]
    public async Task CancellationAfterTheLastPoll_PreservesAnExplicitWriteFailureForTheTool()
    {
        await using var harness = new McpHarness();
        var home = Path.GetDirectoryName(harness.VaultPath)!;
        var vault = VaultIdentity.Of(home, harness.VaultPath);
        using var log = new OwnerLog(home);
        var clock = new ManualClock();
        var waiting = new WaitingToUnlock(clock, () => log.Log);
        var admitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(LockedAppEndpoint.NameFor(vault), vault, waiting, _ => admitted.SetResult(), _ => { });
        using var ended = new CancellationTokenSource();
        await using var connection = new ApproverConnection(harness.Approver.PipeName, vault.Path)
        {
            LockedAppName = app.Name,
            InputEnded = ended.Token,
        };

        var exchange = connection.RequestAsync(Request(), Token).AsTask();
        await admitted.Task.WaitAsync(_promptly, Token);
        log.Dispose();
        clock.Advance(WaitingToUnlock.Expiry);

        // The connection has its answer, but the tool has not decided whether to add its own line yet.
        await Eventually.HoldsAsync(() => exchange.IsCompleted, _promptly, "the connection never read the final status");
        await ended.CancelAsync();
        var (reply, outcome) = await exchange;

        Assert.True(connection.HasInputEnded);
        Assert.Null(reply);
        Assert.Empty(log.Lines());
        Assert.False(McpAudit.Confirmation(outcome, reply?.Recorded));
    }

    /// <summary>
    /// A credential request whose reply was lost may already have been answered by a person, so it is
    /// reported as a failed exchange, which the bridge records, and never put to them a second time (F63).
    /// </summary>
    [Fact]
    public async Task ACredentialReplyLostAfterTheOwnerHadIt_IsNotSentAgain()
    {
        await using var approver = new FakeApprover();
        approver.DropOnce = () => { };
        approver.StartApproving();

        await using var connection = new ApproverConnection(approver.PipeName, _vault);

        var (reply, outcome) = await connection.RequestAsync(Request(), Token);

        Assert.Null(reply);
        Assert.Equal(ApproverOutcome.Failed, outcome);

        await FollowUpAsync(connection);

        AssertOnlyTheFollowUpCameAfter(approver);

        // The follow-up's own attach is the second: a retry would have attached in between.
        Assert.Equal(2, approver.Attaches);
    }

    /// <summary>
    /// An owner that never answers holds a call no longer than the bound: the request is withdrawn there,
    /// the owner's reply to the withdrawal comes back, and nothing is sent again (F01).
    /// </summary>
    [Fact]
    public async Task AnOwnerThatNeverAnswers_IsWithdrawnAtTheBound_AndNotAskedAgain()
    {
        await using var approver = new FakeApprover();
        approver.Hold = true;
        approver.StartApproving();

        var clock = new ManualClock();
        await using var connection = new ApproverConnection(approver.PipeName, _vault) { Clock = clock };

        var call = connection.RequestAsync(Request(), Token).AsTask();
        await approver.Entered.Task.WaitAsync(_promptly, Token);
        clock.Advance(connection.ReleaseBound);
        var (reply, outcome) = await call.WaitAsync(_promptly, Token);

        Assert.Equal(ApproverOutcome.Answered, outcome);
        Assert.NotNull(reply);
        Assert.Equal((AuditMethod.Cancelled, true), (reply.Method, reply.Recorded));
        Assert.Null(reply.Value);

        approver.Held.TrySetResult();
        await FollowUpAsync(connection);

        AssertOnlyTheFollowUpCameAfter(approver);
    }

    /// <summary>
    /// A request far back in the owner's waiting line is not cut off at the bound for one near its front: the place the owner
    /// reports sets the wait to the windows ahead of it and its own, and it is withdrawn only once those have passed.
    /// </summary>
    [Fact]
    public async Task ARequestFarBackInTheLine_WaitsForTheWindowsAheadOfIt()
    {
        await using var approver = new FakeApprover { Place = 11 };
        approver.Hold = true;
        approver.StartApproving();

        var clock = new ManualClock();
        await using var connection = new ApproverConnection(approver.PipeName, _vault) { Clock = clock };

        var call = connection.RequestAsync(Request(), Token).AsTask();
        await approver.Entered.Task.WaitAsync(_promptly, Token);
        clock.Advance(connection.ReleaseBound + TimeSpan.FromSeconds(1));
        await Task.Delay(TimeSpan.FromMilliseconds(300), Token);

        Assert.False(call.IsCompleted, "the request was cut off at the bound for a request near the front of the line");
        Assert.True(LineWaits.For(11) > connection.ReleaseBound);

        clock.Advance(LineWaits.For(11) - connection.ReleaseBound);
        var (reply, outcome) = await call.WaitAsync(_promptly, Token);

        Assert.Equal(ApproverOutcome.Answered, outcome);
        Assert.Equal(AuditMethod.Cancelled, reply!.Method);
    }

    /// <summary>
    /// A client that closes the bridge's standard input has gone, so a call still waiting for the owner is
    /// withdrawn as one the client gave up on, rather than left up for a person until the window ends (F01).
    /// </summary>
    [Fact]
    public async Task InputEnding_WithdrawsTheCallInFlight()
    {
        await using var approver = new FakeApprover();
        approver.Hold = true;
        approver.StartApproving();

        using var inputEnded = new CancellationTokenSource();
        await using var connection = new ApproverConnection(approver.PipeName, _vault) { InputEnded = inputEnded.Token };

        var call = connection.RequestAsync(Request(), Token).AsTask();
        await approver.Entered.Task.WaitAsync(_promptly, Token);

        await inputEnded.CancelAsync();

        var (reply, outcome) = await call.WaitAsync(_promptly, Token);

        Assert.Equal(ApproverOutcome.Answered, outcome);
        Assert.NotNull(reply);
        Assert.Equal((AuditMethod.Cancelled, true), (reply.Method, reply.Recorded));
        Assert.Null(reply.Value);
        Assert.Single(approver.Received);
    }

    /// <summary>A call given up on before it reached the owner has no reply, so the bridge records it, and nothing was sent.</summary>
    [Fact]
    public async Task ACallCancelledBeforeItIsSent_HasNoReply()
    {
        await using var approver = new FakeApprover();
        approver.StartApproving();

        await using var connection = new ApproverConnection(approver.PipeName, _vault);

        using var gaveUp = new CancellationTokenSource();
        await gaveUp.CancelAsync();

        var (reply, _) = await connection.RequestAsync(Request(), gaveUp.Token);

        Assert.Null(reply);
        Assert.Empty(approver.Received);
    }

    /// <summary>
    /// An approver that has stopped is reported as absent, not as a failure, because the refusal
    /// for the first names the command that fixes it and the refusal for the second does not.
    /// </summary>
    [Fact]
    public async Task AnApproverThatStopped_IsReportedAsUnreachable()
    {
        var approver = new FakeApprover();
        approver.StartApproving();

        await using var connection = new ApproverConnection(approver.PipeName, _vault);

        var (first, answered) = await connection.RequestAsync(Request(), Token);

        Assert.NotNull(first);
        Assert.Equal(ApproverOutcome.Answered, answered);

        await approver.DisposeAsync();

        var (second, outcome) = await connection.RequestAsync(Request(), Token);

        Assert.Null(second);
        Assert.Equal(ApproverOutcome.Unreachable, outcome);
    }

    [Fact]
    public async Task Saying_the_bridge_is_loaded_attaches_and_asks_for_nothing_even_with_no_app_open()
    {
        await using (var alone = new ApproverConnection("keypaste-nobody-" + Guid.NewGuid().ToString("N"), _vault))
        {
            await alone.AnnounceAsync(Token);
        }

        await using var approver = new FakeApprover();
        approver.StartApproving();
        await using var connection = new ApproverConnection(approver.PipeName, _vault);

        await connection.AnnounceAsync(Token);

        Assert.Equal(1, approver.Attaches);
        Assert.Empty(approver.Received);
        await FollowUpAsync(connection);
    }
}
