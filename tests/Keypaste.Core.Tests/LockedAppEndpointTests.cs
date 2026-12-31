using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The locked app bounds each wait or status exchange and refuses unreadable requests (law 7).</summary>
[Trait("Level", "Integration")]
public sealed class LockedAppEndpointTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-locked-app-tests-").FullName;
    private readonly VaultIdentity _vault;
    private readonly string _name;
    private readonly ManualClock _clock = new();
    private readonly WaitingToUnlock _waiting;

    public LockedAppEndpointTests()
    {
        _vault = VaultIdentity.Of(_home, Path.Combine(_home, "vault.kdbx"));
        _name = LockedAppEndpoint.NameFor(_vault);
        _waiting = new WaitingToUnlock(_clock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void EachVault_HasItsOwnName_ApartFromItsApproverAndTheApps()
    {
        var other = VaultIdentity.Of(_home, Path.Combine(_home, "other.kdbx"));

        Assert.Equal(ApproverEndpoint.LockedAppPrefix + _vault.Key, _name);
        Assert.NotEqual(LockedAppEndpoint.NameFor(other), _name);
        Assert.NotEqual(ApproverEndpoint.Resolve(null, null, _vault.Key), _name);
        Assert.NotEqual(AppClaim.EndpointFor(_home), _name);
        Assert.True(_name.Length <= 32, "the name is too long to keep its socket path inside macOS's limit");
    }

    [Fact]
    public async Task ARequesterThatFindsTheLockedApp_IsHeld_NamingItselfAndWhatItAsked_AndFollowsItsWait()
    {
        var added = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, _waiting, held => added.TrySetResult(held), _ => { }, _clock);

        var (token, refusal) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Terminal, "terminal", "run npm test", Token);
        var held = await added.Task.WaitAsync(_wait, Token);
        var waitingState = await LockedAppEndpoint.StateAsync(_name, token!, Token);
        _waiting.Unlocked(_vault.Path);
        var unlockedState = await LockedAppEndpoint.StateAsync(_name, token!, Token);

        Assert.Equal(_name, endpoint.Name);
        Assert.Empty(refusal);
        Assert.Equal((token, UnlockWaitKind.Terminal, "terminal", "run npm test", _vault.Path), (held.Token, held.Kind, held.Requester, held.Asked, held.Vault));
        Assert.Equal(UnlockWaitState.Waiting, waitingState);
        Assert.Equal(UnlockWaitState.Unlocked, unlockedState);
    }

    [Fact]
    public async Task ARequesterThatGoesBeforeItsReply_LeavesNothingWaiting_IsRecordedOnce_AndBringsNothingForward_T81()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ends = new List<UnlockWaitEnd>();
        var added = 0;
        waiting.Ended += (_, result) => ends.Add(result.End);
        waiting.Changed += (_, _) =>
        {
            if (holding.TrySetResult() && !resume.Task.Wait(_wait))
            {
                throw new TimeoutException("Timed out waiting for the test to release the held reply.");
            }
        };

        await using var pipe = new NamedPipeServerStream(_name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var connected = pipe.WaitForConnectionAsync(Token);
        var asking = LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", giveUp.Token);
        await connected.WaitAsync(_wait, Token);
        var answering = Task.Run(() => LockedAppEndpoint.AnswerAsync(pipe, _vault, waiting, _ => added++, _clock, Token), Token);
        try
        {
            await holding.Task.WaitAsync(_wait, Token);
            Assert.False(asking.IsCompleted, "The request finished before cancellation.");
            await giveUp.CancelAsync();
            var (token, refusal) = await asking.WaitAsync(_wait, Token);
            Assert.True(token is null, "A cancelled request received a token.");
            Assert.Empty(refusal);

            // Observe the disconnect on the writing end before allowing the reply.
            Assert.Equal(-1, await ReadAsync(pipe));
        }
        finally
        {
            resume.TrySetResult();
            await answering.WaitAsync(_wait, Token);
        }

        Assert.Equal([UnlockWaitEnd.Withdrawn], ends);
        Assert.Empty(waiting.Waiting);
        Assert.Equal(0, added);
        var line = Assert.Single(log.Lines());
        Assert.Equal(("wait_for_unlock", "denied", "cancelled", "claude-code"), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString(), line.GetProperty("client").GetProperty("label").GetString()));
        _clock.Advance(WaitingToUnlock.Expiry);
        Assert.Single(log.Lines());
    }

    /// <summary>Asks again until the wait has ended, as a bridge does while the app writes its line.</summary>
    private static async Task<JsonObject> EndedAsync(Func<Task<JsonObject?>> ask)
    {
        JsonObject? reply = null;
        await Eventually.HoldsAsync(async () => EndpointLines.Text((reply = await ask())!, "state") != nameof(UnlockWaitState.Waiting), _wait, "the wait never ended");
        return reply!;
    }

    [Fact]
    public async Task CancellingAnAgentWait_OnlyEndsThatVaultsAgentRow_AndAcknowledgesOneRecord()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { });
        var agent = waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _)!;
        var terminal = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _)!;
        var elsewhere = waiting.TryAdd(UnlockWaitKind.Agent, "editor", VaultIdentity.Of(_home, Path.Combine(_home, "other.kdbx")), "a value", out _)!;

        async Task<bool?> CancelAsync(string token)
        {
            var reply = await EndedAsync(() => EndpointLines.ExchangeAsync(_name, _wait, _wait, new JsonObject { ["kind"] = "cancel-wait", ["token"] = token }, Token));
            Assert.Equal(nameof(UnlockWaitState.Gone), EndpointLines.Text(reply, "state"));
            Assert.True(reply.ContainsKey("recorded"));
            return reply["recorded"]?.GetValue<bool>();
        }

        Assert.Null(await CancelAsync(terminal.Token));
        Assert.Null(await CancelAsync(elsewhere.Token));
        Assert.Null(await CancelAsync("unknown"));
        Assert.Empty(log.Lines());
        Assert.True(await CancelAsync(agent.Token));
        Assert.True(await CancelAsync(agent.Token));
        Assert.Equal([terminal, elsewhere], waiting.Waiting);
        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(agent.Token));
        var line = Assert.Single(log.Lines());
        Assert.Equal("cancelled", line.GetProperty("method").GetString());
        Assert.Equal(_vault.Key, line.GetProperty("vault").GetString());
        Assert.DoesNotContain(agent.Token, line.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyAnAdmittedAgentCanFollowItsWait_ForItsOwnVault_AfterTheVaultStopsListening()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var other = VaultIdentity.Of(_home, Path.Combine(_home, "other.kdbx"));
        var otherName = LockedAppEndpoint.NameFor(other);
        using var first = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { });
        using var second = LockedAppEndpoint.Listen(otherName, other, waiting, _ => { }, _ => { });
        var (token, _, receipts) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        var (elsewhere, _, samePipe) = await LockedAppEndpoint.WaitAsync(otherName, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        var (terminal, _, noPipe) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Terminal, "terminal", "run npm test", AgentWaitReceipts.NewReference(), Token);

        Assert.NotNull(receipts);
        Assert.Equal(receipts, samePipe);
        Assert.Null(noPipe);
        Assert.False(ApproverEndpoint.IsValidName(receipts, out _));
        Assert.True(receipts.Length <= 32);
        Assert.False(AgentWaitReceipts.IsName(_name));
        Assert.False(AgentWaitReceipts.IsName(receipts[..^1] + "/"));
        Assert.NotNull(token);
        Assert.NotNull(elsewhere);
        Assert.NotNull(terminal);

        async Task<JsonObject> AskAsync(string endpoint, string kind, string which, bool acknowledge = false)
        {
            var request = new JsonObject { ["kind"] = kind, ["token"] = which, ["endpoint"] = endpoint };
            var reply = await EndpointLines.ExchangeAsync(receipts, _wait, _wait, request, Token, acknowledge: acknowledge);
            Assert.NotNull(reply);
            return reply;
        }

        Assert.NotNull((await AskAsync(_name, "cancel-wait", elsewhere))["refusal"]);
        Assert.NotNull((await AskAsync(_name, "wait-state", elsewhere))["refusal"]);
        Assert.NotNull((await AskAsync(_name, "cancel-wait", terminal))["refusal"]);
        Assert.NotNull((await AskAsync(_name, "wait", token))["refusal"]);
        Assert.Empty(log.Lines());
        Assert.Equal(3, waiting.Waiting.Count);

        // The first reply was never acknowledged. The receipt survives the loss of the vault's listener.
        Assert.True((await EndedAsync(async () => await AskAsync(_name, "cancel-wait", token)))["recorded"]!.GetValue<bool>());
        first.Dispose();
        Assert.True((await AskAsync(_name, "cancel-wait", token, acknowledge: true))["recorded"]!.GetValue<bool>());
        Assert.Single(log.Lines());
        Assert.DoesNotContain(token, log.Text(), StringComparison.Ordinal);

        second.Dispose();
        waiting.Lock();
        var status = await AskAsync(otherName, "wait-state", elsewhere, acknowledge: true);
        Assert.Equal(nameof(UnlockWaitState.Gone), EndpointLines.Text(status, "state"));
        Assert.True(status["recorded"]!.GetValue<bool>());
        Assert.Equal(["cancelled", "vault-locked", "vault-locked"], log.Lines().Select(line => line.GetProperty("method").GetString()));
        await Eventually.HoldsAsync(() => !ApproverEndpoint.MayListen(receipts), _wait, "the receipt pipe outlived every acknowledgement");
    }

    [Fact]
    public async Task AnAdmissionReference_CanOnlyRecoverThatWaitOnItsOriginalVault()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var other = VaultIdentity.Of(_home, Path.Combine(_home, "other.kdbx"));
        var otherName = LockedAppEndpoint.NameFor(other);
        using var first = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { });
        using var second = LockedAppEndpoint.Listen(otherName, other, waiting, _ => { }, _ => { });
        var reference = new string('a', 32);
        var wait = new JsonObject
        {
            ["kind"] = "wait",
            ["from"] = "agent",
            ["requester"] = "editor",
            ["asked"] = "a value",
            ["receipts"] = true,
            ["reference"] = reference,
        };
        var held = await EndpointLines.ExchangeAsync(_name, _wait, _wait, wait, Token);
        Assert.NotNull(held);
        var token = EndpointLines.Text(held, "token");
        var receipts = EndpointLines.Text(held, "receipts");
        Assert.NotNull(token);
        Assert.NotNull(receipts);

        var duplicate = await EndpointLines.ExchangeAsync(_name, _wait, _wait, wait, Token);
        Assert.NotNull(duplicate?["refusal"]);
        var recovery = new JsonObject { ["kind"] = "cancel-wait", ["reference"] = reference };
        var wrongVault = await EndpointLines.ExchangeAsync(otherName, _wait, _wait, recovery, Token);
        Assert.NotNull(wrongVault?["refusal"]);
        Assert.Single(waiting.Waiting);
        Assert.Empty(log.Lines());

        var result = await EndedAsync(() => EndpointLines.ExchangeAsync(_name, _wait, _wait, recovery, Token));
        Assert.True(result["recorded"]!.GetValue<bool>());
        Assert.Null(result["token"]);
        Assert.True((await LockedAppEndpoint.CancelAgentAsync(_name, token, receipts)).Recorded);
        Assert.Empty(waiting.Waiting);
        Assert.Single(log.Lines());
        Assert.DoesNotContain(reference, log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(token, log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARepeatedWithdrawal_ConfirmsTheSameWriter_AndCannotHoldUpShutdown(bool useReceipt)
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<UnlockWaitEnd>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writes = 0;
        waiting.Ended += (_, result) => ended.TrySetResult(result.End);
        log.Log.AppendFinished += _ =>
        {
            Interlocked.Increment(ref writes);
            writing.TrySetResult();
            if (!resume.Task.Wait(_wait))
            {
                throw new TimeoutException("The cancellation writer was never released.");
            }
        };

        using var app = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { });
        var (token, _, receipts) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        Assert.NotNull(token);
        Assert.NotNull(receipts);
        async Task ConfirmPendingAsync()
        {
            var request = new JsonObject { ["kind"] = "cancel-wait", ["token"] = token, ["endpoint"] = _name, ["progress"] = true };
            var reply = await EndpointLines.ExchangeAsync(useReceipt ? receipts : _name, _wait, TimeSpan.FromSeconds(1), request, Token);
            Assert.NotNull(reply);
            Assert.Equal(nameof(UnlockWaitState.Waiting), EndpointLines.Text(reply, "state"));
            Assert.Null(reply["recorded"]);
        }

        try
        {
            await ConfirmPendingAsync();
            await writing.Task.WaitAsync(_wait, Token);
            await ConfirmPendingAsync();
            await Task.Run(waiting.Close, Token).WaitAsync(_wait, Token);
            Assert.Equal(1, Volatile.Read(ref writes));
            Assert.Null(waiting.AgentRecord(token, _vault.Key));
            Assert.Empty(waiting.Waiting);
        }
        finally
        {
            resume.TrySetResult();
            await ended.Task.WaitAsync(_wait, Token);
        }

        Assert.Equal(UnlockWaitEnd.Cancelled, await ended.Task);
        Assert.True(waiting.AgentRecord(token, _vault.Key));
        _clock.Advance(WaitingToUnlock.Expiry);
        Assert.Single(log.Lines());
    }

    /// <summary>A receipt that ran out while the app still owed the line would send the bridge to write its own beside it.</summary>
    [Fact]
    public async Task AReceipt_OutlivesItsTimeWhileABusyLogKeepsTheLineOwed()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var refused = 0;
        var owed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        log.Log.AppendFinished += failure => Volatile.Write(ref refused, failure is null ? 0 : 1);
        waiting.Changed += (_, _) =>
        {
            if (Volatile.Read(ref refused) == 1)
            {
                owed.TrySetResult();
            }
        };

        string? token;
        string? receipts;
        using (LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { }))
        {
            (token, _, receipts) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        }

        Assert.NotNull(token);
        Assert.NotNull(receipts);

        using (AuditLog.AcquireWriteLock(log.Path))
        {
            waiting.Refuse(token);
            await owed.Task.WaitAsync(_wait, Token);
            _clock.Advance(WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld + WaitingToUnlock.UnlockedHeld);

            Assert.Equal((null, true), await LockedAppEndpoint.CancelAgentAsync(_name, token, receipts));
        }

        await Eventually.HoldsAsync(() => waiting.AgentRecord(token, _vault.Key) is true, _wait, "the owed line was never written");
        Assert.True((await LockedAppEndpoint.CancelAgentAsync(_name, token, receipts)).Recorded);
        Assert.Equal("cancelled", Assert.Single(log.Lines()).GetProperty("method").GetString());
    }

    [Fact]
    public async Task EachBridgeAtTheWaitingLimit_GetsItsOwnReceiptAndOnlyOneLine()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        using var app = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { });
        var calls = new List<(string Token, string Receipts)>();
        for (var i = 0; i < WaitingToUnlock.MostWaiting; i++)
        {
            var requester = $"editor {i / WaitingToUnlock.MostPerRequester}";
            var (token, _, receipts) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, requester, "a value", AgentWaitReceipts.NewReference(), Token);
            Assert.NotNull(token);
            Assert.NotNull(receipts);
            calls.Add((token, receipts));
        }

        var overflow = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "another", "a value", AgentWaitReceipts.NewReference(), Token);
        Assert.Null(overflow.Token);
        Assert.Null(overflow.Receipts);
        var confirmations = await Task.WhenAll(calls.Select(call => LockedAppEndpoint.CancelAgentAsync(_name, call.Token, call.Receipts))).WaitAsync(_wait, Token);

        Assert.All(confirmations, receipt => Assert.True(receipt.Recorded));
        Assert.Empty(waiting.Waiting);
        _clock.Advance(WaitingToUnlock.Expiry);
        Assert.Equal(WaitingToUnlock.MostWaiting, log.Lines().Count);
        Assert.All(log.Lines(), line => Assert.Equal("cancelled", line.GetProperty("method").GetString()));
    }

    [Fact]
    public async Task EarlierUnacknowledgedWaits_CannotTakeTheNextWaitOffItsReceiptPipe()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        using var app = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { });
        var previous = new List<string>();
        for (var i = 0; i < WaitingToUnlock.MostWaiting * 2; i++)
        {
            var earlier = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
            Assert.NotNull(earlier.Token);
            Assert.NotNull(earlier.Receipts);
            previous.Add(earlier.Token);
            waiting.Refuse(earlier.Token);
        }

        var next = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "another", "a value", AgentWaitReceipts.NewReference(), Token);
        Assert.NotNull(next.Token);
        Assert.NotNull(next.Receipts);
        app.Dispose();
        Assert.True((await LockedAppEndpoint.CancelAgentAsync(_name, next.Token, next.Receipts)).Recorded);
        Assert.Empty(waiting.Waiting);
        foreach (var token in previous)
        {
            Assert.True((await LockedAppEndpoint.CancelAgentAsync(_name, token, next.Receipts)).Recorded);
        }

        _clock.Advance(WaitingToUnlock.Expiry);
        Assert.Equal(previous.Count + 1, log.Lines().Count);
        Assert.All(log.Lines(), line => Assert.Equal("cancelled", line.GetProperty("method").GetString()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATerminalsLock_IsAnsweredWithWhatTheAppEnded_AndHoldsNothing(bool asking)
    {
        var asked = 0;
        using var app = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _clock, () => { asked++; return asking; });

        Assert.Equal(asking, await LockedAppEndpoint.LockAsync(_name, Token));

        Assert.Equal(1, asked);
        Assert.Empty(_waiting.Waiting);
    }

    /// <summary>
    /// A lock slower than a line may take still answers once it is done, so a terminal is never told a vault may be open that has locked. The
    /// app's side runs on the test's clock, moved past its bound; the terminal's runs on the system's, so the lock outlasts its former two seconds.
    /// </summary>
    [Fact]
    public async Task ALockThatTakesLongerThanALine_IsStillAnswered()
    {
        using var app = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _clock, () =>
        {
            _clock.Advance(TimeSpan.FromSeconds(5));
            Thread.Sleep(TimeSpan.FromSeconds(2.5));
            return true;
        });

        Assert.True(await LockedAppEndpoint.LockAsync(_name, Token));
    }

    /// <summary>An app from before this request refuses it, and no app answers it: neither ended anything.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALockNobodyUnderstands_EndedNothing(bool open)
    {
        using var app = open ? LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _clock) : null;

        Assert.False(await LockedAppEndpoint.LockAsync(_name, Token));
    }

    /// <summary>A bridge without a label says which it is, so an agent that calls itself something else each time holds no more places.</summary>
    [Fact]
    public void AnAgentsPlacesAreCountedUnderItsBridge_WhateverItCallsItself()
    {
        JsonObject Ask(string from, string name, string? bridge)
        {
            JsonObject line = new() { ["kind"] = "wait", ["from"] = from, ["requester"] = name, ["asked"] = "a value" };

            if (bridge is not null)
            {
                line["bridge"] = bridge;
            }

            return LockedAppEndpoint.Answer(line, _vault, _waiting);
        }

        for (var i = 0; i < WaitingToUnlock.MostPerRequester; i++)
        {
            Assert.NotNull(Ask("agent", $"tool-{i}", "one")["token"]);
        }

        Assert.NotNull(Ask("agent", "one-more", "one")["refusal"]);
        Assert.NotNull(Ask("agent", "tool-0", "two")["token"]);
        Assert.NotNull(Ask("agent", "one-more", null)["token"]);
        Assert.Equal(["tool-0", "tool-1", "tool-2", "tool-0", "one-more"], _waiting.Waiting.Select(row => row.Requester));
    }

    [Theory]
    [InlineData("terminal", "item names", true)]
    [InlineData("agent", "a value", true)]
    [InlineData("agent", "item names", false)]
    public void OnlyAnAgentLookupWithAReceipt_CanLeaveAnInformationalNotice(string from, string asked, bool receipts)
    {
        using var app = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { });
        var reply = LockedAppEndpoint.Answer(new JsonObject
        {
            ["kind"] = "notice",
            ["from"] = from,
            ["requester"] = "editor",
            ["asked"] = asked,
            ["receipts"] = receipts,
            ["reference"] = AgentWaitReceipts.NewReference(),
        }, _vault, _waiting, app);

        Assert.NotNull(reply["refusal"]);
        Assert.Empty(_waiting.Waiting);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RetryingAReceipt_OnlyRevealsTheNamedVaultsState(bool unlocked)
    {
        var other = VaultIdentity.Of(_home, Path.Combine(_home, "other.kdbx"));
        var otherName = LockedAppEndpoint.NameFor(other);
        using var first = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { });
        using var second = LockedAppEndpoint.Listen(otherName, other, _waiting, _ => { }, _ => { });
        var (token, _, receipts) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        Assert.NotNull(token);
        Assert.NotNull(receipts);
        if (unlocked)
        {
            _waiting.Unlocked(_vault.Path);
        }

        var wrong = await LockedAppEndpoint.StateAsync(otherName, token, receipts, Token);
        Assert.True(wrong.State is null or UnlockWaitState.Gone, $"another vault reported {wrong.State}");
        Assert.Null(wrong.Recorded);
        var right = await LockedAppEndpoint.StateAsync(_name, token, receipts, Token);
        Assert.Equal(unlocked ? UnlockWaitState.Unlocked : UnlockWaitState.Waiting, right.State);
        if (!unlocked)
        {
            Assert.False((await LockedAppEndpoint.CancelAgentAsync(_name, token, receipts)).Recorded);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APausedBridge_RecoversOnlyItsOwnVaultsWriteResult_BeyondTheReceiptPipeLifetime(bool written)
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => written ? log.Log : null);
        var other = VaultIdentity.Of(_home, Path.Combine(_home, "other.kdbx"));
        var otherName = LockedAppEndpoint.NameFor(other);
        using var first = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { });
        using var second = LockedAppEndpoint.Listen(otherName, other, waiting, _ => { }, _ => { });
        var (token, _, receipts) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        Assert.NotNull(token);
        Assert.NotNull(receipts);
        var active = await LockedAppEndpoint.WaitAsync(otherName, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        Assert.Equal(receipts, active.Receipts);
        waiting.Refuse(token);
        _clock.Advance(WaitingToUnlock.UnlockedHeld + TimeSpan.FromSeconds(1));

        Assert.Null((await LockedAppEndpoint.CancelAgentAsync(otherName, token, receipts)).Recorded);
        Assert.Null((await LockedAppEndpoint.CancelAgentAsync(_name, "never held", receipts)).Recorded);
        Assert.Equal(written, (await LockedAppEndpoint.CancelAgentAsync(_name, token, receipts)).Recorded);
        Assert.Equal(written ? 1 : 0, log.Lines().Count);
        Assert.Equal(active.Token, Assert.Single(waiting.Waiting).Token);
        waiting.Unlocked(other.Path);
        _clock.Advance(WaitingToUnlock.UnlockedHeld);
    }

    [Fact]
    public async Task RapidRefusals_CannotGrowTheHistoryOrEvictAPromisedReceipt()
    {
        using var app = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { });
        var (token, _, receipts) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        Assert.NotNull(token);
        Assert.NotNull(receipts);
        _waiting.Refuse(token);

        string? first = null;
        for (var index = 0; index <= AgentWaitReceipts.MostPending; index++)
        {
            var row = _waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _);
            Assert.NotNull(row);
            first ??= row.Token;
            _waiting.Refuse(row.Token);
        }

        Assert.NotNull(first);
        Assert.Null(_waiting.AgentRecord(first, _vault.Key));
        Assert.False((await LockedAppEndpoint.CancelAgentAsync(_name, token, receipts)).Recorded);
    }

    [Fact]
    public void AFullReceiptPipe_RefusesBeforeAdmission_AndTakesNewWaitsOnceOldResultsExpire()
    {
        using var app = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { });
        JsonObject Ask() => LockedAppEndpoint.Answer(new JsonObject
        {
            ["kind"] = "wait",
            ["from"] = "agent",
            ["requester"] = "editor",
            ["asked"] = "a value",
            ["receipts"] = true,
            ["reference"] = AgentWaitReceipts.NewReference(),
        }, _vault, _waiting, app);

        int admitted = 0;
        _waiting.Changed += (_, _) => admitted += _waiting.Waiting.Count;
        var limit = AgentWaitReceipts.MostPending;
        string? oldest = null;
        for (var i = 0; i < limit; i++)
        {
            var reply = Ask();
            var token = EndpointLines.Text(reply, "token");
            Assert.NotNull(token);
            Assert.NotNull(EndpointLines.Text(reply, "receipts"));
            oldest ??= token;
            _waiting.Refuse(token);
        }

        var full = Ask();
        Assert.NotNull(full["refusal"]);
        Assert.Null(full["token"]);
        Assert.Equal(limit, admitted);
        Assert.Empty(_waiting.Waiting);
        _clock.Advance(WaitingToUnlock.UnlockedHeld);
        var after = Ask();
        Assert.NotNull(after["receipts"]);
        var newest = Assert.Single(_waiting.Waiting).Token;
        Assert.Equal(EndpointLines.Text(after, "token"), newest);
        Assert.NotNull(oldest);
        Assert.False(_waiting.AgentRecord(oldest, _vault.Key));
        _waiting.Refuse(newest);
        _clock.Advance(WaitingToUnlock.UnlockedHeld);
        Assert.Empty(_waiting.Waiting);
        Assert.Null(_waiting.AgentRecord(oldest, _vault.Key));
        Assert.False(_waiting.AgentRecord(newest, _vault.Key));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASilentBridgeCannotHoldUpShutdown_OrKeepItsReceiptPipeAlive(bool closing)
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var added = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => added.TrySetResult(), _ => { });
        var (_, _, receipts) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "editor", "a value", AgentWaitReceipts.NewReference(), Token);
        Assert.NotNull(receipts);

        // The app looks at its waits once more after replying, and one it finds expired then is recorded on another thread.
        await added.Task.WaitAsync(_wait, Token);
        if (closing)
        {
            await Task.Run(waiting.Close, Token).WaitAsync(_wait, Token);
            Assert.Null(waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _));
        }
        else
        {
            _clock.Advance(WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld);
        }

        Assert.Empty(waiting.Waiting);
        Assert.Equal(closing ? "vault-locked" : "timed-out", Assert.Single(log.Lines()).GetProperty("method").GetString());
        await Eventually.HoldsAsync(() => !ApproverEndpoint.MayListen(receipts), TimeSpan.FromSeconds(2), "a silent bridge kept the receipt pipe open");
    }

    [Fact]
    public async Task ARequestPastWhatTheAppHolds_IsRefusedWithWhy_AndAnExpiredOneReadsGone()
    {
        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _clock);
        List<string?> tokens = [];

        for (var i = 0; i <= WaitingToUnlock.MostPerRequester; i++)
        {
            tokens.Add((await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", Token)).Token);
        }

        var (_, refusal) = await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", Token);
        _clock.Advance(WaitingToUnlock.Expiry);

        Assert.All(tokens.Take(WaitingToUnlock.MostPerRequester), token => Assert.NotNull(token));
        Assert.Null(tokens[^1]);
        Assert.Contains("ask again once it is unlocked", refusal, StringComparison.Ordinal);
        Assert.Equal(UnlockWaitState.Gone, await LockedAppEndpoint.StateAsync(_name, tokens[0]!, Token));
    }

    [Fact]
    public async Task WithNothingListening_TheRequesterIsToldNoAppAnswered_AndAStoppedListenerLeavesNothing()
    {
        Assert.Equal((null, string.Empty), await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", Token));

        LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _clock).Dispose();

        Assert.Equal((null, string.Empty), await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", Token));
        Assert.Null(await LockedAppEndpoint.StateAsync(_name, "token", Token));
    }

    [Fact]
    public void WhetherAnythingListens_IsKnownWithoutConnecting_SoNoAppCostsNoWait()
    {
        Assert.False(ApproverEndpoint.MayListen(_name), "a name nothing listens on was taken for a listener");

        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _clock);

        Assert.True(ApproverEndpoint.MayListen(_name), "a listening app was not found");
        Assert.Empty(_waiting.Waiting);
    }

    [Theory]
    [InlineData("{\"kind\":\"wait\",\"from\":\"browser\",\"requester\":\"laptop\",\"asked\":\"fill\"}")]
    [InlineData("{\"kind\":\"wait\",\"from\":\"agent\",\"requester\":7,\"asked\":\"a value\"}")]
    [InlineData("{\"kind\":\"unlock\"}")]
    [InlineData("[1,2]")]
    [InlineData("not json")]
    public async Task AnythingTheAppCannotRead_HoldsNothing_FailClosed(string line)
    {
        var added = 0;
        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => added++, _ => { }, _clock);

        var reply = await ExchangeAsync(line);

        Assert.DoesNotContain("token", reply, StringComparison.Ordinal);
        Assert.Equal(0, added);
        Assert.Empty(_waiting.Waiting);
    }

    [Fact]
    public async Task APeerThatSendsNothing_IsLetGoAtTheLineBoundOnTheAppsClock_AndHoldsNothingUp()
    {
        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _clock);
        await using var silent = Peer();
        await silent.ConnectAsync(_wait, Token);

        // Nothing else is answered while the silent peer holds the one instance; its bound passing on the app's clock lets it go.
        var behind = LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", Token);
        await Eventually.HoldsAsync(() => _clock.PendingTimers > 0, _wait, "the app never started bounding the silent peer's line");
        _clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(-1, await ReadAsync(silent));
        Assert.NotNull((await behind.WaitAsync(_wait, Token)).Token);

        var stopping = Task.Run(endpoint.Dispose, Token);
        await stopping.WaitAsync(_wait, Token);
    }

    [Fact]
    public async Task APeerThatNeverHangsUp_IsLetGoWhenTheAppStops()
    {
        var endpoint = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, _clock);
        await using var peer = Peer();
        await peer.ConnectAsync(_wait, Token);
        await peer.WriteAsync(Encoding.UTF8.GetBytes("{\"kind\":\"wait\",\"from\":\"agent\",\"requester\":\"a\",\"asked\":\"b\"}\n"), Token);
        var reply = await ReadLineAsync(peer);

        await Task.Run(endpoint.Dispose, Token).WaitAsync(_wait, Token);

        Assert.Contains("token", reply, StringComparison.Ordinal);
        Assert.Equal(-1, await ReadAsync(peer));
    }

    [Fact]
    public void ANameSomebodyElseTookFirst_IsReported()
    {
        using var taken = TakeName(_name);
        string? reason = null;

        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, why => reason = why, _clock);

        Assert.False(string.IsNullOrEmpty(reason), "a name somebody else holds was not reported");
    }

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task ASocketFileTheRuntimeRefuses_IsNoApp()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess, "Windows has no socket file, and root may connect to any");

        var path = SocketPath(_name);
        using var squatter = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        try
        {
            squatter.Bind(new UnixDomainSocketEndPoint(path));
            squatter.Listen(1);
            File.SetUnixFileMode(path, UnixFileMode.None);

            Assert.Equal((null, string.Empty), await LockedAppEndpoint.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", Token));
        }
        finally
        {
            File.Delete(path);
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_home, recursive: true);
        }
        catch (IOException)
        {
            // A test that cannot clean up its temporary directory has still made its point.
        }
    }

    // Where .NET puts a named pipe on Unix.
    private static string SocketPath(string name) => Path.Combine(Path.GetTempPath(), "CoreFxPipe_") + name;

    // A name held as another user's would be: a directory at the socket path on Unix, which binding cannot replace, and on Windows a pipe this process made first.
    private static IDisposable TakeName(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return new NamedPipeServerStream(name, PipeDirection.InOut, 2, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        }

        var path = SocketPath(name);
        Directory.CreateDirectory(path);
        return new Removed(path);
    }

    private NamedPipeClientStream Peer() =>
        new(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private sealed class Removed(string directory) : IDisposable
    {
        public void Dispose() => Directory.Delete(directory);
    }

    // One line sent as a requester would, and the app's reply, or empty when it sent none.
    private async Task<string> ExchangeAsync(string line)
    {
        await using var peer = Peer();
        await peer.ConnectAsync(_wait, Token);
        await peer.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"), Token);
        return await ReadLineAsync(peer);
    }

    private static async Task<string> ReadLineAsync(Stream peer)
    {
        var read = new List<byte>();
        var one = new byte[1];

        while (await peer.ReadAsync(one, Token).AsTask().WaitAsync(_wait, Token) == 1 && one[0] != (byte)'\n')
        {
            read.Add(one[0]);
        }

        return Encoding.UTF8.GetString([.. read]);
    }

    // The next byte, or -1 once the app has hung up.
    private static async Task<int> ReadAsync(Stream peer)
    {
        var one = new byte[1];

        try
        {
            return await peer.ReadAsync(one, Token).AsTask().WaitAsync(_wait, Token) == 1 ? one[0] : -1;
        }
        catch (IOException)
        {
            return -1;
        }
    }
}
