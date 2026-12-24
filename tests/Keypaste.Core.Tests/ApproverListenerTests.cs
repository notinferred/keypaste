using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The listener and the client over a real named pipe, on whatever platform is running the suite.
/// </summary>
/// <remarks>
/// A real pipe rather than a pair of memory streams, because the thing most likely to be wrong here
/// is platform behaviour rather than logic: Windows consumes a server instance the moment a client
/// connects, while .NET on Unix implements the same API over a Unix domain socket. The one
/// assumption the approver rests on — that two bridges can be connected at once — is only checkable
/// against the real thing, which is why <see cref="TwoBridgesCanBeConnectedAtOnce"/> exists.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class ApproverListenerTests
{
    private static readonly TimeSpan _connectTimeout = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A pipe name no other test or machine will collide with.</summary>
    private static string UniqueName() =>
        "keypaste-tests-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    private static CredentialRequest Request(string entry = "env/dev/STRIPE_KEY") => new()
    {
        Entry = entry,
        Field = "password",
        Reason = "deploy billing to staging",
        Exposure = ["env/**"],
        ClientName = "claude-code",
    };

    private static async Task<ApproverClient> ConnectAsync(string pipeName)
    {
        var client = await ApproverClient.TryConnectAsync(pipeName, _connectTimeout, Token);

        Assert.NotNull(client);
        return client;
    }

    [Fact]
    public async Task ACredentialRequestReachesTheApproverAndTheAnswerComesBack()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);
        await using var client = await ConnectAsync(host.PipeName);

        var reply = await client.RequestAsync(Request(), Token);

        Assert.NotNull(reply);
        Assert.Equal(AuditDecision.Granted, reply.Decision);
        Assert.Equal(AuditMethod.Prompt, reply.Method);
        Assert.Equal(RecordingHandler.Sentinel, reply.Value, StringComparer.Ordinal);

        var seen = Assert.Single(handler.Credentials);
        Assert.Equal("env/dev/STRIPE_KEY", seen.Entry, StringComparer.Ordinal);
        Assert.Equal("deploy billing to staging", seen.Reason, StringComparer.Ordinal);
        Assert.Equal(["env/**"], seen.Exposure);
    }

    [Fact]
    public async Task ANamesRequestReachesTheApproverAndTheNamesComeBack()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);
        await using var client = await ConnectAsync(host.PipeName);

        var reply = await client.ListAsync(new NamesRequest(["env/**"]), Token);

        Assert.NotNull(reply);
        Assert.True(reply.VaultUnlocked);
        Assert.Equal([new ListedEntry(new EntryName("env/dev", "STRIPE_KEY").WithId(), ["password"], [])], reply.Names);
    }

    /// <summary>
    /// Claude Desktop and Claude Code each spawn their own bridge, so two connections at once is the
    /// normal case rather than an edge one. It is also the single behaviour most likely to differ
    /// between Windows named pipes and .NET's Unix emulation of them, which is why it is asserted
    /// against a real pipe on all three platforms in CI rather than reasoned about.
    /// </summary>
    [Fact]
    public async Task TwoBridgesCanBeConnectedAtOnce()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);

        await using var first = await ConnectAsync(host.PipeName);
        await using var second = await ConnectAsync(host.PipeName);

        var one = await first.RequestAsync(Request("env/dev/ONE"), Token);
        var two = await second.RequestAsync(Request("env/dev/TWO"), Token);

        Assert.NotNull(one);
        Assert.NotNull(two);

        // Different connections, so different grant scopes. A shared id would mean one client's
        // approval silently satisfied the other's request (THREATS.md T-3).
        Assert.Equal(2, handler.ConnectionIds.Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>A connection is named by the program on it, read from the system once as it is accepted, and each of its requests is answered under that name.</summary>
    [Fact]
    public async Task AConnectionFromThisProcess_IsNamedByItsPidAndExecutable_OncePerConnection()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);
        await using var client = await ConnectAsync(host.PipeName);

        await client.ListAsync(new NamesRequest(["env/**"]), Token);
        await client.ListAsync(new NamesRequest(["env/**"]), Token);

        var callers = handler.Callers.ToArray();
        Assert.Equal(2, callers.Length);
        Assert.Same(callers[0], callers[1]);

        var caller = callers[0];
        Assert.NotNull(caller);
        Assert.Equal(Environment.ProcessId, caller.Pid);
        Assert.Equal(PathIdentity.Canonical(Environment.ProcessPath!), PathIdentity.Canonical(caller.Path!), StringComparer.FromComparison(PathIdentity.Comparison));

        if (OperatingSystem.IsLinux())
        {
            Assert.Null(caller.Signature);
        }
        else
        {
            Assert.NotEqual(CallerSignature.Unknown, caller.Signature);
        }
    }

    /// <summary>A signature check that throws names the caller's signature unknown and costs the connection nothing.</summary>
    [Fact]
    public async Task ASignatureCheckThatFails_LeavesTheSignatureUnknown()
    {
        var name = UniqueName();
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(server.WaitForConnectionAsync(Token), client.ConnectAsync(Token));

        var caller = PipeCaller.Of(server, new FailingSignatures());

        Assert.Equal((Environment.ProcessId, CallerSignature.Unknown, (string?)null), (caller.Pid, caller.Signature, caller.Signer));
        Assert.NotNull(caller.Path);
    }

    /// <summary>
    /// A grant belongs to the process the human approved for, so the approver has to be told when
    /// that process goes away. Without this, grants would outlive the connection that earned them.
    /// </summary>
    [Fact]
    public async Task WhenABridgeDisconnects_TheApproverIsTold()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);

        var client = await ConnectAsync(host.PipeName);
        await client.RequestAsync(Request(), Token);
        await client.DisposeAsync();

        await handler.Gone.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Single(handler.Disconnections);
    }

    /// <summary>
    /// Nobody listening is the ordinary case — the human has not started the approver — and it has
    /// to be a null answer rather than an exception, because the bridge turns it into a denial with
    /// a line in the audit log (SECURITY.md laws 3 and 7).
    /// </summary>
    [Fact]
    public async Task WithNoApproverRunning_ConnectingReportsItRatherThanThrowing()
    {
        var client = await ApproverClient.TryConnectAsync(UniqueName(), TimeSpan.FromMilliseconds(500), Token);

        Assert.Null(client);
    }

    /// <summary>Names shaped as an ordinary vault's are, and far more of them than one frame holds.</summary>
    private static IReadOnlyList<ListedEntry> Crowd(int count) =>
        [.. Enumerable.Range(0, count)
            .Select(i => new ListedEntry(new EntryName("env/dev/services", $"SERVICE_ACCOUNT_ACCESS_TOKEN_AB_{i:D4}").WithId(), [], []))];

    /// <summary>
    /// A vault with more names than one frame can carry is answered, and the connection lives.
    /// </summary>
    /// <remarks>
    /// The inverse of <see cref="AGarbageFrame_CostsThatConnectionAndNoOther"/>. There, ending the
    /// connection is the right answer to a peer's nonsense. Here nobody did anything wrong — the
    /// person simply has a thousand entries — and an unbounded reply would make the write throw,
    /// <see cref="ApproverListener"/> swallow it, and the agent hear only that something had gone
    /// wrong.
    /// </remarks>
    [Fact]
    public async Task AHugeListing_IsAnsweredAndTheConnectionSurvives()
    {
        var handler = new RecordingHandler { Names = Crowd(1000) };
        await using var host = Host.Start(handler);
        await using var client = await ConnectAsync(host.PipeName);

        var reply = await client.ListAsync(new NamesRequest(["env/**"]), Token);

        Assert.NotNull(reply);
        Assert.False(reply.Complete);
        Assert.NotEmpty(reply.Names);

        // The connection is still there, which is the half a reply on its own would not have shown.
        Assert.NotNull(await client.RequestAsync(Request(), Token));
    }

    /// <summary>
    /// A vault with more names than one frame can carry does not cost the connection its grants.
    /// </summary>
    /// <remarks>
    /// Asserted separately because it fails for a different reason and it is the harm a person would
    /// actually notice: a torn-down connection takes <c>Disconnected</c> with it, and a grant is
    /// scoped to the connection the approver minted it for. Listing your own vault would have
    /// silently revoked the approval you gave a minute ago, and the next request would ask again.
    /// </remarks>
    [Fact]
    public async Task AHugeListing_DoesNotRevokeThisConnectionsGrants()
    {
        var handler = new RecordingHandler { Names = Crowd(1000) };
        await using var host = Host.Start(handler);
        await using var client = await ConnectAsync(host.PipeName);

        await client.ListAsync(new NamesRequest(["env/**"]), Token);

        Assert.Empty(handler.Disconnections);
    }

    /// <summary>
    /// A listing its bridge reads slowly is still delivered whole, and the connection keeps its grants.
    /// </summary>
    /// <remarks>
    /// A full frame waits on the reader wherever the pipe holds less than a frame, as Windows' and macOS's do.
    /// A bound on every delivery cut it after a second under load, and the bridge's reconnect then asked a
    /// person again for what they had just approved.
    /// </remarks>
    [Fact]
    public async Task AHugeListing_ReadSlowly_IsDeliveredAndTheConnectionSurvives()
    {
        var handler = new RecordingHandler { Names = Crowd(1000) };
        var clock = new ManualClock();
        await using var host = Host.Start(handler, clock: clock);
        await using var pipe = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(Token);
        using var framer = new MessageFramer(pipe, ownsStream: false);

        await framer.WriteAsync(ApproverProtocol.Encode(new NamesRequest(["env/**"])), Token);
        await handler.Listed.Task.WaitAsync(_connectTimeout, Token);
        // The slow read itself: longer than the one-second bound a stopping listener puts on a delivery.
        clock.Advance(TimeSpan.FromSeconds(1.5));

        var listing = await framer.ReadAsync(Token);
        Assert.NotNull(listing);
        Assert.True(ApproverProtocol.TryDecode(listing, out NamesReply? reply));
        Assert.False(reply.Complete);
        Assert.NotEmpty(reply.Names);

        await framer.WriteAsync(ApproverProtocol.Encode(Request()), Token);
        Assert.NotNull(await framer.ReadAsync(Token));
        Assert.Empty(handler.Disconnections);
    }

    /// <summary>
    /// A reply nobody reads cannot hold a stopping listener: its delivery ends a second after the stop.
    /// </summary>
    [Fact]
    public async Task AReplyNobodyReads_EndsOneSecondAfterTheListenerStops()
    {
        var handler = new RecordingHandler { Names = Crowd(1000) };
        var clock = new ManualClock();
        var host = Host.Start(handler, clock: clock);
        await using var pipe = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(Token);
        using var framer = new MessageFramer(pipe, ownsStream: false);

        await framer.WriteAsync(ApproverProtocol.Encode(new NamesRequest(["env/**"])), Token);
        await handler.Listed.Task.WaitAsync(_connectTimeout, Token);

        // A pipe that holds the whole frame has nothing left to deliver once stopped, so no second is set.
        var stopping = host.DisposeAsync().AsTask();
        await Eventually.HoldsAsync(() => stopping.IsCompleted || clock.PendingTimers > 0, _connectTimeout, "the stopping listener neither finished nor bounded the delivery");

        if (!stopping.IsCompleted)
        {
            clock.Advance(TimeSpan.FromSeconds(1) - TimeSpan.FromTicks(1));
            Assert.False(stopping.IsCompleted, "the delivery ended before its second was up");
            clock.Advance(TimeSpan.FromTicks(1));
        }

        await stopping.WaitAsync(_connectTimeout, Token);
        Assert.Single(handler.Disconnections);
    }

    /// <summary>
    /// A release too large to send is answered with a refusal, and the connection lives.
    /// </summary>
    /// <remarks>
    /// The credential half of <see cref="AHugeListing_IsAnsweredAndTheConnectionSurvives"/>, and the
    /// worse of the two: a listing that fails costs a person their approval, while this one fails
    /// <em>after</em> they gave it. The refusal fits by construction — it carries no value — so it
    /// travels the connection that is still open rather than arriving as a hangup.
    /// </remarks>
    [Fact]
    public async Task AnUndeliverableRelease_IsAnsweredAndTheConnectionSurvives()
    {
        var handler = new RecordingHandler { Value = new string('n', 100_000) };
        await using var host = Host.Start(handler);
        await using var client = await ConnectAsync(host.PipeName);

        var reply = await client.RequestAsync(Request(), Token);

        Assert.NotNull(reply);
        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal(AuditMethod.Undeliverable, reply.Method);
        Assert.Null(reply.Value);

        // The connection is still usable, which is the half a reply on its own would not have shown.
        handler.Value = RecordingHandler.Sentinel;

        var next = await client.RequestAsync(Request(), Token);

        Assert.NotNull(next);
        Assert.Equal(RecordingHandler.Sentinel, next.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// A release too large to send does not cost the connection its grants.
    /// </summary>
    /// <remarks>
    /// Asserted separately, for the reason
    /// <see cref="AHugeListing_DoesNotRevokeThisConnectionsGrants"/> gives. Here the revoked grant is
    /// the one that was minted for this very request: the write threw, the <c>finally</c> ran
    /// <c>Disconnected</c>, and the approval a person had just given was thrown away before anybody
    /// could use it.
    /// </remarks>
    [Fact]
    public async Task AnUndeliverableRelease_DoesNotRevokeThisConnectionsGrants()
    {
        var handler = new RecordingHandler { Value = new string('n', 100_000) };
        await using var host = Host.Start(handler);
        await using var client = await ConnectAsync(host.PipeName);

        await client.RequestAsync(Request(), Token);

        Assert.Empty(handler.Disconnections);
    }

    /// <summary>
    /// A process opening connections it never uses cannot exhaust the approver: one over the cap is
    /// closed as soon as it connects, those already served keep working, and a place freed by a
    /// hang-up is served again.
    /// </summary>
    [Fact]
    public async Task AConnectionOverTheCap_IsClosedAndTheOthersAreServed()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler, maxConnections: 2);

        await using var first = await ConnectAsync(host.PipeName);
        var second = await ConnectAsync(host.PipeName);
        Assert.NotNull(await first.ListAsync(new NamesRequest(["env/**"]), Token));
        Assert.NotNull(await second.ListAsync(new NamesRequest(["env/**"]), Token));

        await using (var third = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await third.ConnectAsync(Token);
            Assert.Equal(0, await third.ReadAsync(new byte[1], Token));
        }

        Assert.NotNull(await first.RequestAsync(Request(), Token));

        await second.DisposeAsync();
        await handler.Gone.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);

        await using var fourth = await ConnectAsync(host.PipeName);
        Assert.NotNull(await fourth.ListAsync(new NamesRequest(["env/**"]), Token));
    }

    /// <summary>
    /// A peer that sends nonsense costs its own connection and nothing else. The approver holds the
    /// unlocked vault, so it is the last process in keypaste that may be taken down by something
    /// somebody sent it.
    /// </summary>
    [Fact]
    public async Task AGarbageFrame_CostsThatConnectionAndNoOther()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);

        // A raw pipe, so the frame really is garbage. Going through ApproverClient would have
        // encoded something well-formed and proved nothing.
        await using (var rude = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await rude.ConnectAsync(Token);
            await rude.WriteAsync(Encoding.UTF8.GetBytes("this is not json at all\n"), Token);
            await rude.FlushAsync(Token);

            // The approver hangs up rather than answering a message it could not read.
            var buffer = new byte[1];
            Assert.Equal(0, await rude.ReadAsync(buffer, Token));
        }

        // ...and it is still serving everybody else.
        await using var polite = await ConnectAsync(host.PipeName);

        Assert.NotNull(await polite.ListAsync(new NamesRequest(["env/**"]), Token));
    }

    /// <summary>
    /// A request is read under one frame, however large an env set's reply may be, so a peer's bytes
    /// past it cost that connection and nothing else. The request is one the owner would
    /// answer if it read it whole.
    /// </summary>
    [Fact]
    public async Task ARequestPastOneFrame_EndsItsConnection_AndTheOthersAreServed()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);
        var request = ApproverProtocol.Encode(new EnvRequest("billing", ["npm"], new string('d', 100_000)) { Vault = "/v", Session = "s" });
        byte[] oversized = [.. request, (byte)'\n'];
        Assert.True(request.Length > MessageFramer.MaximumPayloadBytes);

        await using (var rude = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await rude.ConnectAsync(Token);

            try
            {
                await rude.WriteAsync(oversized, Token);
                await rude.FlushAsync(Token);
            }
            catch (IOException)
            {
                // The owner hung up before it had read the rest.
            }

            Assert.True(await HungUpAsync(rude), "the owner answered a request past one frame");
        }

        Assert.Empty(handler.Envs);

        await using var polite = await ConnectAsync(host.PipeName);
        Assert.NotNull(await polite.ListAsync(new NamesRequest(["env/**"]), Token));
    }

    /// <summary>An env set past one frame reaches its runner whole, in the reply only a runner reads, and the connection keeps serving.</summary>
    [Fact]
    public async Task AnEnvSetPastOneFrame_ReachesItsRunnerWhole_AndTheConnectionSurvives()
    {
        var certificate = new string('c', 1024 * 1024);
        var handler = new RecordingHandler { Value = certificate };
        await using var host = Host.Start(handler);
        await using var client = await ConnectAsync(host.PipeName);

        var reply = await client.ReleaseEnvAsync(new EnvRequest("billing", ["npm", "start"], "/d") { Vault = "/v", Session = "s" }, Token);

        Assert.NotNull(reply);
        Assert.Equal(EnvOutcome.Resolved, reply.Set.Outcome);
        Assert.Equal(certificate, Assert.Single(reply.Set.Variables).Value, StringComparer.Ordinal);

        handler.Value = RecordingHandler.Sentinel;
        Assert.Equal(RecordingHandler.Sentinel, (await client.RequestAsync(Request(), Token))?.Value);
        Assert.Empty(handler.Disconnections);
    }

    /// <summary>Whether the other end closed the pipe: a read that ends, or one the close tore down.</summary>
    private static async Task<bool> HungUpAsync(NamedPipeClientStream pipe)
    {
        try
        {
            return await pipe.ReadAsync(new byte[1], Token) == 0;
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>
    /// A peer that hangs up while its request waits for a person withdraws that request, so the
    /// prompt comes down rather than waiting out its window for an answer nobody will receive.
    /// </summary>
    [Fact]
    public async Task AHangUpWhileARequestWaits_WithdrawsIt()
    {
        var handler = new RecordingHandler { HoldRequests = true };
        await using var host = Host.Start(handler);

        await using var peer = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await peer.ConnectAsync(Token);
        byte[] request = [.. ApproverProtocol.Encode(Request()), (byte)'\n'];
        await peer.WriteAsync(request, Token);
        await peer.FlushAsync(Token);
        await handler.Asking.Task.WaitAsync(_connectTimeout, Token);

        await peer.DisposeAsync();

        await handler.Withdrawn.Task.WaitAsync(_connectTimeout, Token);
        await handler.Gone.Task.WaitAsync(_connectTimeout, Token);
        Assert.Single(handler.Disconnections);
    }

    /// <summary>
    /// A reply decided after its peer hung up never reaches it, and the handler is told, with the reply, so what it handed over
    /// can be taken back, such as a share link made for a terminal that went.
    /// </summary>
    [Fact]
    public async Task AReplyToAPeerThatHungUp_IsToldToTheHandlerAsUndelivered()
    {
        var handler = new RecordingHandler { HoldRequests = true };
        await using var host = Host.Start(handler);

        await using var peer = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await peer.ConnectAsync(Token);
        byte[] request = [.. ApproverProtocol.Encode(Request()), (byte)'\n'];
        await peer.WriteAsync(request, Token);
        await peer.FlushAsync(Token);
        await handler.Asking.Task.WaitAsync(_connectTimeout, Token);

        await peer.DisposeAsync();

        var (asked, answered) = await handler.Unsent.Task.WaitAsync(_connectTimeout, Token);
        Assert.True(ApproverProtocol.TryDecode(asked, out CredentialRequest? decoded));
        Assert.Equal("env/dev/STRIPE_KEY", decoded.Entry);
        Assert.Contains("\"withdrawn\"", System.Text.Encoding.UTF8.GetString(answered), StringComparison.Ordinal);
    }

    /// <summary>
    /// A reply whose write the pipe refused never reached its peer; one whose bytes were written reached it, though the flush
    /// after them failed, as a Windows pipe's can once a pending read saw the peer close, so only the first is undelivered.
    /// </summary>
    [Theory]
    [InlineData("write", false)]
    [InlineData("flush", true)]
    public async Task AFailedWriteIsUndelivered_AndAFailedFlushAfterTheBytesIsNot(string failing, bool delivered)
    {
        await using var counted = new WriteCountingStream(new BrokenPipe(failing));
        using var framer = new MessageFramer(counted, ownsStream: false);

        var failed = await ApproverListener.DeliverAsync(framer, counted, [1, 2, 3], MessageFramer.MaximumFrameBytes, Token);

        Assert.NotNull(failed);
        Assert.IsType<IOException>(failed.Value.Error);
        Assert.Equal(delivered, failed.Value.Delivered);
    }

    [Fact]
    public async Task AReplyWrittenAndFlushed_IsNoFailure()
    {
        await using var counted = new WriteCountingStream(new MemoryStream());
        using var framer = new MessageFramer(counted, ownsStream: false);

        Assert.Null(await ApproverListener.DeliverAsync(framer, counted, [1, 2, 3], MessageFramer.MaximumFrameBytes, Token));
        Assert.Equal(1, counted.Writes);
    }

    /// <summary>
    /// A place still being written to a peer that reads nothing, as a Windows pipe's write waits for its reader, is given up with the
    /// reply's delivery, so a lock or a shutdown never waits on it.
    /// </summary>
    [Fact]
    public async Task APlaceAPeerNeverReads_IsGivenUpWithTheReplysDelivery()
    {
        await using var unread = new UnreadPipe();
        using var framer = new MessageFramer(unread, ownsStream: false);
        var places = new ApproverListener.PlaceWriter(framer);
        places.Tell(1);
        await unread.Writing.Task.WaitAsync(_connectTimeout, Token);
        using var delivery = new CancellationTokenSource();

        var told = ApproverListener.Told(places.CloseAsync(), delivery.Token);
        Assert.False(told.IsCompleted);
        await delivery.CancelAsync();

        Assert.False(await told.WaitAsync(_connectTimeout, Token));
    }

    /// <summary>A pipe whose peer reads nothing: a write never finishes.</summary>
    private sealed class UnreadPipe : MemoryStream
    {
        internal TaskCompletionSource Writing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Writing.TrySetResult();
            return new ValueTask(Task.Delay(Timeout.Infinite, cancellationToken));
        }
    }

    /// <summary>A pipe whose peer went: its write, or only its flush after the bytes, fails as "pipe is broken".</summary>
    private sealed class BrokenPipe(string failing) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            failing == "write" ? ValueTask.FromException(new IOException("Pipe is broken.")) : base.WriteAsync(buffer, cancellationToken);

        public override Task FlushAsync(CancellationToken cancellationToken) =>
            failing == "flush" ? Task.FromException(new IOException("Pipe is broken.")) : base.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// A bridge whose client gives up withdraws the request it sent and still reads the owner's reply,
    /// which says whether the owner recorded it; the connection then ends (THREATS.md T-6).
    /// </summary>
    [Fact]
    public async Task AWithdrawnRequest_IsStillAnswered_ThenItsConnectionEnds()
    {
        var handler = new RecordingHandler { HoldRequests = true };
        await using var host = Host.Start(handler);

        await using var client = await ConnectAsync(host.PipeName);
        using var givingUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var waiting = client.RequestAsync(Request(), givingUp.Token).AsTask();
        await handler.Asking.Task.WaitAsync(_connectTimeout, Token);

        await givingUp.CancelAsync();
        var reply = await waiting.WaitAsync(_connectTimeout, Token);

        Assert.NotNull(reply);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Cancelled), (reply.Decision, reply.Method));
        Assert.True(handler.Withdrawn.Task.IsCompleted);
        await handler.Gone.Task.WaitAsync(_connectTimeout, Token);
        Assert.False(client.IsConnected);
        Assert.Null(await client.ListAsync(new NamesRequest([]), Token));
    }

    /// <summary>
    /// A save its agent gives up on is withdrawn like a credential request, so the bridge reads the owner's reply, which says
    /// the owner recorded it, rather than recording a second line of its own (THREATS.md T-6).
    /// </summary>
    [Fact]
    public async Task AWithdrawnSave_IsStillAnswered_WithWhetherTheOwnerRecordedIt()
    {
        var handler = new RecordingHandler { HoldRequests = true };
        await using var host = Host.Start(handler);

        await using var client = await ConnectAsync(host.PipeName);
        using var givingUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var request = new SaveRequest { Item = "work/github", Field = "API_TOKEN", Reason = "rotate", Exposure = ["**"] };
        var waiting = client.SaveAsync(request, givingUp.Token).AsTask();
        await handler.Asking.Task.WaitAsync(_connectTimeout, Token);

        await givingUp.CancelAsync();
        var reply = await waiting.WaitAsync(_connectTimeout, Token);

        Assert.NotNull(reply);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Cancelled, true), (reply.Decision, reply.Method, reply.Recorded));
        Assert.True(handler.Withdrawn.Task.IsCompleted);
    }

    /// <summary>An item change its agent gives up on is withdrawn the same way, and its reply read.</summary>
    [Fact]
    public async Task AWithdrawnItemChange_IsStillAnswered_WithWhetherTheOwnerRecordedIt()
    {
        var handler = new RecordingHandler { HoldRequests = true };
        await using var host = Host.Start(handler);

        await using var client = await ConnectAsync(host.PipeName);
        using var givingUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var request = new ItemChangeRequest { Entry = "work/github", Change = "move_to_recycle_bin", Reason = "retired", Exposure = ["**"] };
        var waiting = client.ChangeItemAsync(request, givingUp.Token).AsTask();
        await handler.Asking.Task.WaitAsync(_connectTimeout, Token);

        await givingUp.CancelAsync();
        var reply = await waiting.WaitAsync(_connectTimeout, Token);

        Assert.NotNull(reply);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Cancelled, true), (reply.Decision, reply.Method, reply.Recorded));
        Assert.True(handler.Withdrawn.Task.IsCompleted);
    }

    /// <summary>A request its caller gave up on before it was written never reaches the owner, so nothing there records it.</summary>
    [Fact]
    public async Task ARequestCancelledBeforeItIsWritten_IsNeverSent()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);

        await using var client = await ConnectAsync(host.PipeName);
        using var gaveUp = new CancellationTokenSource();
        await gaveUp.CancelAsync();

        Assert.Null(await client.RequestAsync(Request(), gaveUp.Token));
        Assert.NotNull(await client.ListAsync(new NamesRequest([]), Token));
        Assert.Empty(handler.Credentials);
    }

    /// <summary>
    /// A peer that sends while its request is being decided has broken the one-exchange-at-a-time
    /// protocol: the request is withdrawn and the connection ends, with no reply.
    /// </summary>
    [Fact]
    public async Task APeerThatSpeaksOutOfTurn_LosesItsRequestAndItsConnection()
    {
        var handler = new RecordingHandler { HoldRequests = true };
        await using var host = Host.Start(handler);

        await using var rude = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await rude.ConnectAsync(Token);
        byte[] request = [.. ApproverProtocol.Encode(Request()), (byte)'\n'];
        await rude.WriteAsync(request, Token);
        await rude.FlushAsync(Token);
        await handler.Asking.Task.WaitAsync(_connectTimeout, Token);

        await rude.WriteAsync(Encoding.UTF8.GetBytes("{}\n"), Token);
        await rude.FlushAsync(Token);

        await handler.Withdrawn.Task.WaitAsync(_connectTimeout, Token);
        var buffer = new byte[1];
        Assert.Equal(0, await rude.ReadAsync(buffer, Token));

        // The listener closes the pipe before it records the disconnection, so the end of the stream can arrive first.
        await handler.Gone.Task.WaitAsync(_connectTimeout, Token);
        Assert.Single(handler.Disconnections);
    }

    [Fact]
    public async Task AClientThatHasBeenDisposed_AnswersNullRatherThanThrowing()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);

        var client = await ConnectAsync(host.PipeName);
        await client.DisposeAsync();

        Assert.Null(await client.RequestAsync(Request(), Token));
        Assert.Null(await client.ListAsync(new NamesRequest([]), Token));
    }

    /// <summary>
    /// A handler written before grants and lock existed answers them with its interface's refusals:
    /// it lists nothing, ends nothing and does not lock.
    /// </summary>
    [Fact]
    public async Task AFakeHandlerWithoutTheNewMethods_RefusesThem()
    {
        await using var host = Host.Start(new RecordingHandler());
        await using var client = await ConnectAsync(host.PipeName);

        var locked = await client.LockAsync(new LockRequest(), Token);

        Assert.NotNull(locked);
        Assert.False(locked.Locked);
        Assert.Contains("does not lock", locked.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// 1.0.0's <c>keypaste run --token</c> sends a token-env request, which 1.0.1 removed: it is answered with an env refusal 1.0.0
    /// prints, saying token runs were removed, rather than a closed connection it would print as an owner that did not answer. The
    /// handler is never asked, and the connection lives.
    /// </summary>
    [Fact]
    public async Task ATokenRunFrom1_0_0_IsRefusedSayingTokenRunsWereRemoved_AndTheConnectionSurvives()
    {
        var handler = new RecordingHandler();
        await using var host = Host.Start(handler);
        await using var pipe = new NamedPipeClientStream(
            ".", host.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(Token);
        using var framer = new MessageFramer(pipe, ownsStream: false);
        var tokenRun = ApproverFrame.Versioned(
            """{"kind":"token-env","vault":"/v.kdbx","session":"s1","token":"kpt_abcd_SECRETISH","project":"acme-api","profile":"staging","command":["deploy"],"directory":"/home/me/acme"}""");

        await framer.WriteAsync(tokenRun, Token);
        var frame = await framer.ReadAsync(Token);

        Assert.NotNull(frame);
        Assert.True(ApproverProtocol.TryDecode(frame, out EnvReply? reply), $"Expected an env reply, got: {Encoding.UTF8.GetString(frame)}");
        Assert.Equal(EnvOutcome.NoSession, reply.Set.Outcome);
        Assert.Equal(ApproverListener.TokenRunsRemoved, reply.Reason);
        Assert.DoesNotContain("SECRETISH", Encoding.UTF8.GetString(frame), StringComparison.Ordinal);
        Assert.Empty(handler.Envs);
        Assert.Empty(handler.Credentials);

        await framer.WriteAsync(ApproverProtocol.Encode(Request()), Token);
        Assert.NotNull(await framer.ReadAsync(Token));
        Assert.Empty(handler.Disconnections);
    }

    /// <summary>A listener running on its own pipe, torn down with the test.</summary>
    private sealed class Host : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly ApproverListener _listener;
        private readonly Task _running;

        private Host(string pipeName, ApproverListener listener)
        {
            PipeName = pipeName;
            _listener = listener;
            _running = listener.RunAsync(_stop.Token);
        }

        internal string PipeName { get; }

        internal static Host Start(IApproverHandler handler, int maxConnections = ApproverListener.MaxConnections, TimeProvider? clock = null)
        {
            var name = UniqueName();

            // No readiness probe: the listener binds in its constructor, so by the time this
            // returns the pipe exists. A probe would also have cost a connection and a
            // disconnection, which the counts in these tests would then have had to explain away.
            return new Host(name, new ApproverListener(name, handler, maxConnections) { Clock = clock ?? TimeProvider.System });
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();

            try
            {
                await _running;
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
            {
                // Tearing the listener down is how it stops.
            }

            _listener.Dispose();
            _stop.Dispose();
        }
    }

    private sealed class FailingSignatures : ICodeSignatures
    {
        public (CallerSignature State, string? Signer) Check(string executable, MacAuditToken? running) => throw new IOException("the program could not be read");
    }

    private sealed class RecordingHandler : IApproverHandler
    {
        internal const string Sentinel = "sk_live_listener_sentinel";

        internal ConcurrentBag<CredentialRequest> Credentials { get; } = [];

        internal ConcurrentBag<EnvRequest> Envs { get; } = [];

        internal ConcurrentBag<string> ConnectionIds { get; } = [];

        internal ConcurrentQueue<AuditCaller?> Callers { get; } = new();

        internal ConcurrentBag<string> Disconnections { get; } = [];

        internal TaskCompletionSource Gone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>When set, a credential request waits until it is withdrawn, as one in front of a person does.</summary>
        internal bool HoldRequests { get; init; }

        internal TaskCompletionSource Asking { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Withdrawn { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource Listed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>The first request whose reply never reached its peer, and that reply, copied before the listener zeroes them.</summary>
        internal TaskCompletionSource<(byte[] Request, byte[] Reply)> Unsent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>What the approver has to say. One ordinary entry unless a test says otherwise.</summary>
        internal IReadOnlyList<ListedEntry> Names { get; set; } = [new ListedEntry(new EntryName("env/dev", "STRIPE_KEY").WithId(), ["password"], [])];

        /// <summary>What a release carries. Settable so a test can hand back a field no frame holds.</summary>
        internal string Value { get; set; } = Sentinel;

        public ValueTask<AttachReply> AttachAsync(AttachRequest request, string connectionId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(AttachReply.To("test-session"));

        public ValueTask<NamesReply> ListAsync(NamesRequest request, string connectionId, CancellationToken cancellationToken)
        {
            ConnectionIds.Add(connectionId);
            Callers.Enqueue(PipeCaller.Current);
            Listed.TrySetResult();

            return ValueTask.FromResult(new NamesReply(true, Names, string.Empty, true));
        }

        public async ValueTask<CredentialReply> RequestAsync(CredentialRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Credentials.Add(request);
            ConnectionIds.Add(connectionId);

            if (HoldRequests)
            {
                await HoldUntilWithdrawnAsync(cancellationToken);

                return new CredentialReply
                {
                    Decision = AuditDecision.Denied,
                    Method = AuditMethod.Cancelled,
                    Reason = "withdrawn",
                };
            }

            return new CredentialReply
            {
                Decision = AuditDecision.Granted,
                Method = AuditMethod.Prompt,
                Reason = "a person approved this request",
                Entry = request.Entry,
                Value = Value,
            };
        }

        /// <summary>Waits until withdrawn, as a save in front of a person does, and says this owner recorded it.</summary>
        public async ValueTask<SaveReply> SaveAsync(SaveRequest request, string connectionId, CancellationToken cancellationToken)
        {
            await HoldUntilWithdrawnAsync(cancellationToken);

            return new SaveReply(AuditDecision.Denied, AuditMethod.Cancelled, "withdrawn") { Recorded = true };
        }

        /// <summary>Waits until withdrawn, as an item change in front of a person does, and says this owner recorded it.</summary>
        public async ValueTask<ItemChangeReply> ChangeItemAsync(ItemChangeRequest request, string connectionId, CancellationToken cancellationToken)
        {
            await HoldUntilWithdrawnAsync(cancellationToken);

            return new ItemChangeReply(AuditDecision.Denied, AuditMethod.Cancelled, "withdrawn") { Recorded = true };
        }

        public ValueTask<EnvReply> ReleaseEnvAsync(EnvRequest request, string connectionId, CancellationToken cancellationToken)
        {
            Envs.Add(request);

            return ValueTask.FromResult(
                new EnvReply(EnvResolved.Released(request.Project, [new EnvVariable("STRIPE_KEY", Value)]), string.Empty));
        }

        public void Undelivered(string connectionId, ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply) =>
            Unsent.TrySetResult((request.ToArray(), reply.ToArray()));

        public void Disconnected(string connectionId)
        {
            Disconnections.Add(connectionId);
            Gone.TrySetResult();
        }

        private async Task HoldUntilWithdrawnAsync(CancellationToken cancellationToken)
        {
            Asking.TrySetResult();

            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                Withdrawn.TrySetResult();
            }
        }
    }
}
