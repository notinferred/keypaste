using System.Text.Json.Nodes;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A requester waiting for a locked vault's unlock (S-0008b): it goes on once the vault opens, is refused once its 45 seconds run out on
/// the app's clock or the app holds no more, is refused as with no app when none listens, and stops at once when cancelled (law 7).
/// </summary>
[Trait("Level", "Integration")]
public sealed class UnlockHoldTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-unlock-hold-").FullName;
    private readonly ManualClock _appClock = new();
    private readonly VaultIdentity _vault;
    private readonly string _name;
    private readonly WaitingToUnlock _waiting;

    public UnlockHoldTests()
    {
        _vault = VaultIdentity.Of(_home, Path.Combine(_home, "vault.kdbx"));
        _name = LockedAppEndpoint.NameFor(_vault);
        _waiting = new WaitingToUnlock(_appClock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public async Task A_requester_goes_on_once_its_vault_is_unlocked()
    {
        using var endpoint = Listen();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var waiting = UnlockHold.WaitAsync(_name, UnlockWaitKind.Terminal, "terminal", "run npm test", TimeProvider.System, held.SetResult, null, Token);
        await held.Task.WaitAsync(_wait, Token);
        Assert.False(waiting.IsCompleted, "the requester went on before the unlock");
        _waiting.Unlocked(_vault.Path);

        Assert.Equal((UnlockHoldOutcome.Unlocked, string.Empty), await waiting.WaitAsync(_wait, Token));
    }

    [Fact]
    public async Task A_requester_is_refused_once_its_time_runs_out_on_the_apps_clock()
    {
        using var endpoint = Listen();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var waiting = UnlockHold.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", TimeProvider.System, held.SetResult, null, Token);
        await held.Task.WaitAsync(_wait, Token);
        _appClock.Advance(WaitingToUnlock.Expiry);

        var (outcome, refusal) = await waiting.WaitAsync(_wait, Token);
        Assert.Equal(UnlockHoldOutcome.StayedLocked, outcome);
        Assert.Contains("in time", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_app_that_turns_the_requester_away_is_out_of_reach_and_none_is_started()
    {
        var home = Directory.CreateTempSubdirectory("keypaste-hold-reach-").FullName;

        try
        {
            using var starter = new FakeAppStarter(() => null);
            var closed = new ClosedAppStart(new ClosedApp(starter, home, TimeProvider.System), "vault.kdbx");
            using var app = new RefusingPipe(_name);

            var (outcome, refusal) = await UnlockHold.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", TimeProvider.System, null, closed, Token);

            Assert.Equal(("OutOfReach", string.Empty, 0), (outcome.ToString(), refusal, starter.Starts));
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Fact]
    public async Task A_requester_the_app_holds_no_more_of_is_refused_unrecorded_there_and_none_listening_is_no_app_T81()
    {
        Assert.Equal((UnlockHoldOutcome.NoApp, string.Empty), await UnlockHold.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", TimeProvider.System, null, null, Token));

        using var endpoint = Listen();

        for (var i = 0; i < WaitingToUnlock.MostPerRequester; i++)
        {
            Assert.NotNull(_waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, "a value", out _));
        }

        var (outcome, refusal) = await UnlockHold.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", TimeProvider.System, null, null, Token);
        Assert.Equal(UnlockHoldOutcome.Refused, outcome);
        Assert.Contains("ask again once it is unlocked", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancelled_wait_ends_at_once()
    {
        using var endpoint = Listen();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var waiting = UnlockHold.WaitAsync(_name, UnlockWaitKind.Agent, "claude-code", "a value", TimeProvider.System, held.SetResult, null, cancel.Token);
        await held.Task.WaitAsync(_wait, Token);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(_wait, Token));
    }

    [Fact]
    public async Task A_cancellation_during_admission_keeps_the_reply_and_withdraws_the_held_request()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_appClock, () => log.Log);
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting.Changed += (_, _) =>
        {
            if (holding.TrySetResult() && !resume.Task.Wait(_wait))
            {
                throw new TimeoutException("The reply was never released.");
            }
        };

        using var endpoint = LockedAppEndpoint.Listen(_name, _vault, waiting, _ => { }, _ => { }, _appClock);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var request = UnlockHold.WaitForAgentAsync(_name, "editor", "a value", TimeProvider.System, null, cancel.Token);
        try
        {
            await holding.Task.WaitAsync(_wait, Token);
            await cancel.CancelAsync();
        }
        finally
        {
            resume.TrySetResult();
        }

        Assert.Equal(UnlockHoldOutcome.StayedLocked, (await request.WaitAsync(_wait, Token)).Outcome);
        Assert.Empty(waiting.Waiting);
        Assert.Equal("cancelled", Assert.Single(log.Lines()).GetProperty("method").GetString());
        _appClock.Advance(WaitingToUnlock.Expiry);
        Assert.Single(log.Lines());
    }

    /// <summary>The bridge left the line to the app, so a write that then fails is tried again rather than lost.</summary>
    [Fact]
    public async Task A_deadline_crossing_an_unfinished_write_is_neither_confirmation_nor_a_failed_write()
    {
        using var log = new OwnerLog(_home);
        var opened = 0;
        var bridgeClock = new ManualClock();
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new WaitingToUnlock(_appClock, () =>
        {
            if (Interlocked.Increment(ref opened) > 1)
            {
                return log.Log;
            }

            writing.TrySetResult();
            if (!resume.Task.Wait(_wait))
            {
                throw new TimeoutException("The failing writer was never released.");
            }

            return null;
        });
        var delivered = new TaskCompletionSource<UnlockWait>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = LockedAppEndpoint.Listen(_name, _vault, waiting, held => delivered.TrySetResult(held), _ => { });
        var asking = UnlockHold.WaitForAgentAsync(app.Name, "editor", "a value", bridgeClock, null, Token);
        var row = await delivered.Task.WaitAsync(_wait, Token);
        await Eventually.HoldsAsync(() => bridgeClock.PendingTimers == 1, _wait, "the bridge never polled");
        var elapsed = WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld;
        var expiring = Task.Run(() => _appClock.Advance(elapsed), Token);
        try
        {
            await writing.Task.WaitAsync(_wait, Token);
            bridgeClock.Advance(elapsed);
            var verdict = await asking.WaitAsync(_wait, Token);
            Assert.Equal(UnlockHoldOutcome.Recording, verdict.Outcome);
        }
        finally
        {
            resume.TrySetResult();
            await expiring.WaitAsync(_wait, Token);
        }

        await Eventually.HoldsAsync(() => waiting.AgentRecord(row.Token, _vault.Key) is true, _wait, "the owed line was never written");
        Assert.Equal("timed-out", Assert.Single(log.Lines()).GetProperty("method").GetString());
    }

    [Theory]
    [InlineData(true, UnlockHoldOutcome.StayedLocked)]
    [InlineData(false, UnlockHoldOutcome.Unrecorded)]
    public async Task The_last_poll_can_still_learn_the_result_of_a_pending_write(bool recorded, UnlockHoldOutcome expected)
    {
        var bridgeClock = new ManualClock();
        var withdrawals = 0;
        JsonObject Answer(JsonObject request) => EndpointLines.Text(request, "kind") switch
        {
            "wait" => new JsonObject { ["token"] = "held" },
            "cancel-wait" when ++withdrawals == 2 => new JsonObject { ["state"] = nameof(UnlockWaitState.Gone), ["recorded"] = recorded },
            _ => new JsonObject { ["state"] = nameof(UnlockWaitState.Waiting) },
        };
        using var app = new KnockListener(_name, (pipe, stop) => EndpointLines.AnswerAsync(
            pipe, Answer, TimeSpan.FromSeconds(1), TimeProvider.System, stop), _ => { });

        var asking = UnlockHold.WaitForAgentAsync(_name, "editor", "a value", bridgeClock, null, Token);
        await Eventually.HoldsAsync(() => bridgeClock.PendingTimers == 1, _wait, "the bridge never polled");
        bridgeClock.Advance(WaitingToUnlock.Expiry + WaitingToUnlock.UnlockedHeld);

        Assert.Equal(expected, (await asking.WaitAsync(_wait, Token)).Outcome);
        Assert.Equal(2, withdrawals);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_older_app_can_still_report_an_unlock_but_cannot_confirm_a_cancellation(bool cancel)
    {
        JsonObject Answer(JsonObject line) => EndpointLines.Text(line, "kind") switch
        {
            "wait" => new JsonObject { ["token"] = _waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _)?.Token },
            "wait-state" => new JsonObject { ["state"] = _waiting.StateOf(EndpointLines.Text(line, "token")!).ToString() },
            _ => new JsonObject { ["refusal"] = "keypaste did not understand the request" },
        };

        using var endpoint = new KnockListener(_name, (pipe, stop) => EndpointLines.AnswerAsync(
            pipe, Answer, TimeSpan.FromSeconds(1), TimeProvider.System, stop), _ => { });
        using var cancelWait = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var request = UnlockHold.WaitForAgentAsync(_name, "editor", "a value", TimeProvider.System, null, cancelWait.Token);
        await Eventually.HoldsAsync(() => _waiting.Waiting.Count == 1, _wait, "the older app never held the wait");

        if (cancel)
        {
            await cancelWait.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request.WaitAsync(_wait, Token));
            Assert.Single(_waiting.Waiting);
            _appClock.Advance(WaitingToUnlock.Expiry);
        }
        else
        {
            _waiting.Unlocked(_vault.Path);
            Assert.Equal(UnlockHoldOutcome.Unlocked, (await request.WaitAsync(_wait, Token)).Outcome);
        }

        Assert.Empty(_waiting.Waiting);
    }

    // On the real clock, so advancing the waiting list's cannot cut a status check short at the endpoint's line bound.
    private LockedAppEndpoint Listen() => LockedAppEndpoint.Listen(_name, _vault, _waiting, _ => { }, _ => { }, TimeProvider.System);
}
