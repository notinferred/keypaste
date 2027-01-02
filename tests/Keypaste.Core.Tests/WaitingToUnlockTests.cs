using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Browser;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The one list of requests waiting for a locked vault (S-0008a), or for the reload of an unlocked one another program saved: each held up to 45 seconds with its requester's words sanitized
/// (THREATS.md T-1), bounded in all and per requester, finished by its vault's unlock, and recorded before it reads as gone (law 3).
/// </summary>
[Trait("Level", "Integration")]
public sealed class WaitingToUnlockTests : IDisposable
{
    // Agents and terminals, which keypaste can't recognize, have all places but the last quarter.
    private const int _agentPlaces = 9;

    private readonly string _home = Directory.CreateTempSubdirectory("keypaste-waiting-").FullName;
    private readonly ManualClock _clock = new();
    private readonly VaultIdentity _vault;
    private readonly VaultIdentity _other;

    public WaitingToUnlockTests()
    {
        _vault = VaultIdentity.Of(_home, Path.Combine(_home, "vault.kdbx"));
        _other = VaultIdentity.Of(_home, Path.Combine(_home, "other.kdbx"));
    }

    public void Dispose() => Directory.Delete(_home, recursive: true);

    [Fact]
    public void A_request_waits_naming_its_requester_its_vault_and_what_it_asked_until_its_time_runs_out()
    {
        var waiting = new WaitingToUnlock(_clock);

        var held = waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, "a value", out var refusal);

        Assert.NotNull(held);
        Assert.Empty(refusal);
        Assert.Equal(("claude-code", "a value", _vault.Path, _vault.Key), (held.Requester, held.Asked, held.Vault, held.VaultKey));
        Assert.Equal(_clock.GetUtcNow() + WaitingToUnlock.Expiry, held.Expires);
        Assert.Equal(TimeSpan.FromSeconds(45), WaitingToUnlock.Expiry);
        Assert.False(held.WakesTheUnlock);
        Assert.Equal([held], waiting.Waiting);
        Assert.Equal(UnlockWaitState.Waiting, waiting.StateOf(held.Token));
    }

    [Fact]
    public void What_a_requester_says_is_sanitized_and_capped_as_an_item_title_is_T1_T81()
    {
        var waiting = new WaitingToUnlock(_clock);

        var held = waiting.TryAdd(UnlockWaitKind.Agent, "evil‮agent\n<b>" + new string('x', 200), _vault, "run\u0007 npm​ test" + new string('y', 400), out _)!;

        Assert.DoesNotContain('‮', held.Requester);
        Assert.DoesNotContain('\n', held.Requester);
        Assert.DoesNotContain('<', held.Requester);
        Assert.True(held.Requester.Length <= WaitingToUnlock.LongestRequester, $"the requester's name was {held.Requester.Length} long");
        Assert.DoesNotContain('\u0007', held.Asked);
        Assert.DoesNotContain('​', held.Asked);
        Assert.True(held.Asked.Length <= WaitingToUnlock.LongestAsked, $"what it asked was {held.Asked.Length} long");
    }

    /// <summary>A request waiting for a reload counts against the same limits, is on no unlock screen and is ended by no unlock.</summary>
    [Fact]
    public async Task A_request_waiting_for_a_reload_shares_the_limits_and_is_no_unlock_request()
    {
        var waiting = new WaitingToUnlock(_clock, () => throw new InvalidOperationException("the vault's owner records it"));
        var told = 0;
        waiting.Changed += (_, _) => told++;
        var until = _clock.GetUtcNow() + TimeSpan.FromMinutes(5);

        var first = waiting.TryAddForReload(UnlockWaitKind.Agent, "claude-code", _vault, until, out _)!;
        var second = waiting.TryAddForReload(UnlockWaitKind.Agent, "claude-code", _vault, _clock.GetUtcNow() + TimeSpan.FromSeconds(5), out _)!;

        Assert.Empty(waiting.Waiting);
        Assert.Equal([first, second], waiting.WaitingForReload);
        Assert.Equal(0, told);
        Assert.Equal(_clock.GetUtcNow() + WaitingToUnlock.Expiry, first.Expires);

        Assert.All(Enumerable.Range(0, _agentPlaces - 2), at => Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, $"value {at}", out var _)));
        Assert.Null(waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, "a value", out _));

        waiting.Unlocked(_vault.Path);
        Assert.Empty(waiting.Waiting);
        Assert.Equal([first, second], waiting.WaitingForReload);

        _clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(UnlockWaitEnd.Expired, await second.Reload!.Task);
        waiting.EndForReload(first, UnlockWaitEnd.Reloaded);
        waiting.EndForReload(first, UnlockWaitEnd.Cancelled);
        Assert.Equal(UnlockWaitEnd.Reloaded, await first.Reload!.Task);
        Assert.Empty(waiting.WaitingForReload);
    }

    [Fact]
    public async Task Closing_ends_a_wait_for_a_reload()
    {
        var waiting = new WaitingToUnlock(_clock);
        var held = waiting.TryAddForReload(UnlockWaitKind.Terminal, "terminal", _vault, _clock.GetUtcNow() + WaitingToUnlock.Expiry, out _)!;

        waiting.Close();

        Assert.True(waiting.IsClosing);
        Assert.Equal(UnlockWaitEnd.Locked, await held.Reload!.Task);
        Assert.Null(waiting.TryAddForReload(UnlockWaitKind.Terminal, "terminal", _vault, _clock.GetUtcNow() + WaitingToUnlock.Expiry, out _));
    }

    /// <summary>A Windows command keeps its backslashes on the row, whose words only the person reads, so its name is the program's path.</summary>
    [Fact]
    public void A_command_s_windows_path_keeps_its_backslashes_and_nothing_else_structural()
    {
        var waiting = new WaitingToUnlock(_clock);

        var held = waiting.TryAdd(UnlockWaitKind.Terminal, "keypaste run", _vault, @"run C:\tools\deploy.exe --to <prod>", out _)!;

        Assert.Equal(@"run C:\tools\deploy.exe --to prod", held.Asked);
    }

    /// <summary>The list shares its places with the requests the person is asked about, and agents and terminals, which it can't recognize, leave the last three to a browser.</summary>
    [Fact]
    public void The_list_holds_what_the_line_has_places_for_the_rest_refused_as_busy_T81()
    {
        var line = new PromptTurns();
        Assert.True(line.TryTakePlace(isRecognized: true));
        var waiting = new WaitingToUnlock(_clock, places: line);

        for (var i = 0; i < _agentPlaces; i++)
        {
            Assert.NotNull(waiting.TryAdd(i % 2 == 0 ? UnlockWaitKind.Agent : UnlockWaitKind.Terminal, $"agent {i}", _vault, "a value", out _));
        }

        var past = waiting.TryAdd(UnlockWaitKind.Agent, "someone new", _vault, "a value", out var full);
        var browsers = Enumerable.Range(0, 3).Select(_ => waiting.TryAdd(UnlockWaitKind.Browser, "Chrome", _vault, "logins", null, out var _, isRecognized: true)).ToList();

        Assert.Null(past);
        Assert.Equal("too many requests are waiting for keypaste to be unlocked; ask again once it is", full);
        Assert.Equal([true, true, false], browsers.Select(browser => browser is not null));
        Assert.Equal(WaitingRequests.MaximumInLine - 1, waiting.Waiting.Count);

        waiting.Refuse(browsers[0]!.Token);
        Assert.True(line.TryTakePlace(isRecognized: true));
    }

    /// <summary>However often one request is repeated it has one place, until the last of its repeats ends, and another tool's or a terminal's keeps its own.</summary>
    [Theory]
    [InlineData(UnlockWaitKind.Agent)]
    [InlineData(UnlockWaitKind.Terminal)]
    public void Repeats_of_one_request_take_one_place(UnlockWaitKind kind)
    {
        var line = new PromptTurns { Limits = ApprovalLimits.Default with { MostWaiting = 3 } };
        var waiting = new WaitingToUnlock(_clock, places: line);
        var repeats = Enumerable.Range(0, WaitingToUnlock.MostRepeats).Select(_ => waiting.TryAdd(kind, "some-tool", _vault, "the same value", out var _)).ToList();

        Assert.DoesNotContain(null, repeats);
        Assert.Null(waiting.TryAdd(kind, "some-tool", _vault, "the same value", out _));
        Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Agent, "codex", _vault, "a value", out _));

        foreach (var repeat in repeats.Skip(1))
        {
            waiting.Refuse(repeat!.Token);
        }

        Assert.True(line.TryTakePlace(isRecognized: true));
        Assert.False(line.TryTakePlace(isRecognized: true));
        waiting.Refuse(repeats[0]!.Token);
        Assert.True(line.TryTakePlace(isRecognized: true));
    }

    /// <summary>However many agents wait, a command the person types still has a place, and agents and commands together leave one to a browser.</summary>
    [Fact]
    public void Agents_leave_a_place_for_a_command_the_person_types()
    {
        var waiting = new WaitingToUnlock(_clock);

        for (var i = 0; i < _agentPlaces; i++)
        {
            Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Agent, "fake", _vault, $"value {i}", out _));
        }

        Assert.Null(waiting.TryAdd(UnlockWaitKind.Agent, "codex", _vault, "a value", out _));
        Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _));
        Assert.Null(waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm start", out _));
        Assert.NotNull(waiting.TryAdd(UnlockWaitKind.Browser, "Chrome", _vault, "logins", out _));
    }

    /// <summary>The relay attaches to whichever vault opens, while something pressed in a page's list names its own.</summary>
    [Fact]
    public void An_unlock_lets_its_vaults_requests_and_the_relays_go_on_and_leaves_another_vaults_waiting()
    {
        var waiting = new WaitingToUnlock(_clock);
        List<UnlockWaitEnded> ended = [];
        waiting.Ended += (_, end) => ended.Add(end);
        var mine = waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, "a value", out _)!;
        var held = new BrowserUnlockHeld(new string('a', 32), BrowserIdentity.ChromeWebStore, "laptop", "github.com", "fill your login", _clock.GetUtcNow() + WaitingToUnlock.Expiry, "https://github.com");
        var browser = waiting.TryAdd(UnlockWaitKind.Browser, "laptop", _other, "fill github.com", held, out _)!;
        var pressed = waiting.TryAdd(UnlockWaitKind.Browser, "Chrome", _other, "add a login", out _)!;
        var theirs = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _other, "run npm test", out _)!;

        waiting.Unlocked(_vault.Path);

        Assert.Equal(UnlockWaitState.Unlocked, waiting.StateOf(mine.Token));
        Assert.Equal(UnlockWaitState.Unlocked, waiting.StateOf(browser.Token));
        Assert.Equal(UnlockWaitState.Waiting, waiting.StateOf(theirs.Token));
        Assert.Equal(UnlockWaitState.Waiting, waiting.StateOf(pressed.Token));
        Assert.True(browser.WakesTheUnlock);
        Assert.Equal([new UnlockWaitEnded(mine, UnlockWaitEnd.Unlocked), new UnlockWaitEnded(browser, UnlockWaitEnd.Unlocked)], ended);

        _clock.Advance(WaitingToUnlock.UnlockedHeld);

        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(mine.Token));
        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(new string('0', 32)));
    }

    [Fact]
    public void A_request_left_to_expire_is_recorded_before_it_reads_as_gone_even_with_nobody_asking_law_3()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        UnlockWaitState? whenEnded = null;
        var lineWhenEnded = 0;
        var held = waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, "run npm test", out _)!;
        waiting.Ended += (_, _) =>
        {
            whenEnded = waiting.StateOf(held.Token);
            lineWhenEnded = log.Lines().Count;
        };

        _clock.Advance(WaitingToUnlock.Expiry);

        Assert.Equal(UnlockWaitState.Gone, whenEnded);
        Assert.Equal(1, lineWhenEnded);
        var line = Assert.Single(log.Lines());
        Assert.Equal(("wait_for_unlock", "denied", "timed-out", "claude-code"), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString(), line.GetProperty("client").GetProperty("label").GetString()));
        Assert.Contains("run npm test", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal(_vault.Key, line.GetProperty("vault").GetString());
        Assert.Empty(waiting.Waiting);
    }

    [Fact]
    public void A_refusal_and_a_lock_are_recorded_and_an_unlock_is_not()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var refused = waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, "a value", out _)!;
        var unlocked = waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _other, "a value", out _)!;

        waiting.Refuse(refused.Token);
        waiting.Unlocked(_other.Path);
        var locked = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "load acme", out _)!;
        waiting.Lock();

        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(refused.Token));
        Assert.Equal(UnlockWaitState.Unlocked, waiting.StateOf(unlocked.Token));
        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(locked.Token));
        Assert.Equal(["cancelled", "vault-locked"], log.Lines().Select(line => line.GetProperty("method").GetString()));
        Assert.Equal("terminal", log.Lines()[1].GetProperty("client").GetProperty("name").GetString());
        Assert.Equal(["agent", "terminal"], log.Lines().Select(line => line.GetProperty("actor").GetString()));
    }

    [Fact]
    public void A_request_whose_requester_went_before_its_reply_is_recorded_once_and_reads_gone_law_3_T81()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        List<UnlockWaitEnded> ended = [];
        waiting.Ended += (_, end) => ended.Add(end);
        var withdrawn = waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, "a value", out _)!;
        var locked = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _)!;

        waiting.Withdraw(withdrawn.Token);
        waiting.Withdraw(withdrawn.Token);
        waiting.Lock();
        waiting.Withdraw(locked.Token);

        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(withdrawn.Token));
        Assert.Equal([new UnlockWaitEnded(withdrawn, UnlockWaitEnd.Withdrawn), new UnlockWaitEnded(locked, UnlockWaitEnd.Locked)], ended);
        Assert.Equal(["cancelled", "vault-locked"], log.Lines().Select(line => line.GetProperty("method").GetString()));
        Assert.Contains("a value", log.Lines()[0].GetProperty("reason").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_cancellation_crossing_expiry_waits_for_the_same_record_and_can_read_it_again_briefly()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var held = waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _)!;
        bool? duringAppend = false;
        UnlockWaitState? duringCancellation = null;
        log.Log.AppendFinished += _ =>
        {
            duringCancellation = waiting.CancelAgent(held.Token, _vault.Key, released: false);
            duringAppend = waiting.AgentRecord(held.Token, _vault.Key);
        };

        _clock.Advance(WaitingToUnlock.Expiry);

        Assert.Null(duringAppend);
        Assert.Equal(UnlockWaitState.Waiting, duringCancellation);
        Assert.Equal(UnlockWaitState.Gone, waiting.CancelAgent(held.Token, _vault.Key, released: false));
        Assert.True(waiting.AgentRecord(held.Token, _vault.Key));
        Assert.Null(waiting.AgentRecord(held.Token, _other.Key));
        _clock.Advance(WaitingToUnlock.UnlockedHeld);
        waiting.CancelAgent(held.Token, _vault.Key, released: false);
        Assert.Null(waiting.AgentRecord(held.Token, _vault.Key));
        Assert.Equal("timed-out", Assert.Single(log.Lines()).GetProperty("method").GetString());
    }

    [Fact]
    public void Reading_the_list_during_an_expiry_cannot_finish_unrelated_rows_ahead_of_their_turn()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var first = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "first", out _)!;
        var second = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "second", out _)!;
        List<string> ended = [];
        waiting.Ended += (_, result) => ended.Add(result.Request.Asked);
        log.Log.AppendFinished += _ => Assert.Empty(waiting.Waiting);

        _clock.Advance(WaitingToUnlock.Expiry);

        Assert.Equal([first.Asked, second.Asked], ended);
        Assert.Equal(2, log.Lines().Count);
    }

    /// <summary>A bridge stops asking after two seconds, so while the log is busy the app keeps the line it owes and says the agent still waits.</summary>
    [Fact]
    public async Task An_agents_end_the_busy_log_refused_is_written_once_it_is_free_and_only_then_reads_as_gone()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var held = waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _)!;
        var ended = 0;
        waiting.Ended += (_, _) => Interlocked.Increment(ref ended);

        using (AuditLog.AcquireWriteLock(log.Path))
        {
            waiting.Refuse(held.Token);

            Assert.Empty(waiting.Waiting);
            Assert.Equal(UnlockWaitState.Waiting, waiting.StateOf(held.Token));
            Assert.True(waiting.StartCancellation(held.Token, _vault.Key));
            Assert.Null(waiting.AgentRecord(held.Token, _vault.Key));
            Assert.Equal(0, Volatile.Read(ref ended));
            Assert.Empty(log.Lines());
        }

        await Eventually.HoldsAsync(() => Volatile.Read(ref ended) == 1, TimeSpan.FromSeconds(30), "the line was never written");
        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(held.Token));
        Assert.True(waiting.AgentRecord(held.Token, _vault.Key));
        Assert.Equal("cancelled", Assert.Single(log.Lines()).GetProperty("method").GetString());
    }

    /// <summary>A terminal or browser hears at once, since a browser's refusal starts its hold-back; its line follows, and its row counts until then.</summary>
    [Fact]
    public async Task A_terminals_end_the_busy_log_refused_is_told_at_once_and_written_once_it_is_free()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var held = Enumerable.Range(0, _agentPlaces)
            .Select(at => waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, $"run test {at}", out var _)!).ToList();
        List<UnlockWaitEnded> ended = [];
        waiting.Ended += (_, result) => ended.Add(result);

        using (AuditLog.AcquireWriteLock(log.Path))
        {
            _clock.Advance(WaitingToUnlock.Expiry);

            Assert.Equal(held, ended.Select(result => result.Request));
            Assert.All(held, request => Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(request.Token)));
            Assert.Null(waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _));
        }

        await Eventually.HoldsAsync(() => log.FinishedLines() == held.Count, TimeSpan.FromSeconds(30), "a line was never written");
        await Eventually.HoldsAsync(() => waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _) is not null, TimeSpan.FromSeconds(30), "the rows still count");
        Assert.All(log.Lines(), line => Assert.Equal("timed-out", line.GetProperty("method").GetString()));
        Assert.Equal(held.Count, ended.Count);
    }

    /// <summary>One vault's checks come one after another, so none may wait for a write, its own or another's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_check_answers_while_a_write_is_held_up(bool cancels)
    {
        using var log = new OwnerLog(_home);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = new WaitingToUnlock(_clock, () =>
        {
            writing.TrySetResult();
            Assert.True(resume.Task.Wait(TimeSpan.FromSeconds(60)), "the writes were never let go");
            return log.Log;
        });
        var held = Enumerable.Range(0, _agentPlaces)
            .Select(i => waiting.TryAdd(UnlockWaitKind.Agent, $"agent {i}", _vault, "a value", out _)!).ToList();
        var ending = Task.Run(() => _clock.Advance(WaitingToUnlock.Expiry), TestContext.Current.CancellationToken);

        try
        {
            await writing.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            var states = await Task.Run(() => held.ConvertAll(request => cancels
                ? waiting.CancelAgent(request.Token, _vault.Key, released: true)
                : waiting.StateOf(request.Token, _vault.Key)), TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.All(states, state => Assert.Equal(UnlockWaitState.Waiting, state));
        }
        finally
        {
            resume.TrySetResult();
            await ending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }

        await Eventually.HoldsAsync(() => log.FinishedLines() == held.Count, TimeSpan.FromSeconds(30), "a line was never written");
        Assert.All(log.Lines(), line => Assert.Equal("timed-out", line.GetProperty("method").GetString()));
    }

    /// <summary>Nobody else writes a terminal's or a browser's line, so a log that can't be opened for a moment doesn't lose it.</summary>
    [Fact]
    public async Task A_terminals_line_waits_out_a_log_that_cannot_be_opened()
    {
        using var log = new OwnerLog(_home);
        var tries = 0;
        var waiting = new WaitingToUnlock(_clock, () => Interlocked.Increment(ref tries) > 3 ? log.Log : null);
        var held = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _)!;

        waiting.Refuse(held.Token);

        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(held.Token));
        await Eventually.HoldsAsync(() => log.FinishedLines() == 1, TimeSpan.FromSeconds(30), "the line was never written");
        Assert.Equal("cancelled", Assert.Single(log.Lines()).GetProperty("method").GetString());
    }

    /// <summary>A try that throws is a line not written, so it is tried again, whichever try it was.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_try_that_throws_leaves_the_line_owed_and_it_is_written_once(int throws)
    {
        using var log = new OwnerLog(_home);
        var tries = 0;
        var waiting = new WaitingToUnlock(_clock, () =>
        {
            var now = Interlocked.Increment(ref tries);
            return now == throws ? throw new InvalidOperationException("the log failed in a way nobody expected") : now < throws ? null : log.Log;
        });
        var held = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _)!;

        waiting.Refuse(held.Token);

        await Eventually.HoldsAsync(() => log.FinishedLines() > 0, TimeSpan.FromSeconds(30), "the line was never written");
        waiting.Close();
        Assert.Equal("cancelled", Assert.Single(log.Lines()).GetProperty("method").GetString());
    }

    /// <summary>An agent's bridge is still asking, so a try that throws hands it the line at once.</summary>
    [Fact]
    public void A_try_that_throws_hands_an_agents_line_to_its_bridge()
    {
        var waiting = new WaitingToUnlock(_clock, () => throw new InvalidOperationException("the log failed in a way nobody expected"));
        var held = waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _)!;

        waiting.Refuse(held.Token);

        Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(held.Token));
        Assert.False(waiting.AgentRecord(held.Token, _vault.Key));
    }

    /// <summary>The quit writes a line it owes itself once the log is free, since on a busy computer no other thread may come free within its one second.</summary>
    [Fact]
    public void Closing_writes_a_terminals_owed_line_once_the_log_is_free()
    {
        using var log = new OwnerLog(_home);
        using var busy = AuditLog.AcquireWriteLock(log.Path);
        Assert.NotNull(busy);
        var quit = Environment.CurrentManagedThreadId;
        WaitingToUnlock? waiting = null;

        // Every other thread's try finds the log busy: only the quit's own frees it.
        waiting = new WaitingToUnlock(_clock, () =>
        {
            if (waiting!.IsClosing && Environment.CurrentManagedThreadId == quit)
            {
                busy.Dispose();
            }

            return log.Log;
        });
        var held = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _)!;

        waiting.Refuse(held.Token);
        Assert.Empty(log.Lines());

        waiting.Close();

        Assert.Equal("cancelled", Assert.Single(log.Lines()).GetProperty("method").GetString());
    }

    /// <summary>A line another thread is writing as the quit begins is left to it, so it is in the log once.</summary>
    [Fact]
    public async Task Closing_leaves_a_line_another_thread_is_writing_to_it()
    {
        using var log = new OwnerLog(_home);
        using var writing = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var quit = Environment.CurrentManagedThreadId;
        var refused = false;
        var twice = false;
        var waiting = new WaitingToUnlock(_clock, () =>
        {
            if (!refused)
            {
                refused = true;
                return null;
            }

            if (Environment.CurrentManagedThreadId == quit)
            {
                twice = true;
                return log.Log;
            }

            writing.Set();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(60)), "the write was never let go");
            return log.Log;
        });
        var held = waiting.TryAdd(UnlockWaitKind.Terminal, "terminal", _vault, "run npm test", out _)!;

        try
        {
            waiting.Refuse(held.Token);
            Assert.True(writing.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), "the line was never tried again");

            waiting.Close();

            Assert.False(twice, "the quit wrote a line another thread was writing");
        }
        finally
        {
            resume.Set();
        }

        await Eventually.HoldsAsync(() => log.FinishedLines() > 0, TimeSpan.FromSeconds(30), "the line was never written");
        Assert.Single(log.Lines());
    }

    /// <summary>A quit waits no longer for a busy log than before: the line goes back to the bridge, which is told the app wrote none.</summary>
    [Fact]
    public async Task Closing_while_the_log_is_busy_hands_the_line_back()
    {
        using var log = new OwnerLog(_home);
        var waiting = new WaitingToUnlock(_clock, () => log.Log);
        var held = waiting.TryAdd(UnlockWaitKind.Agent, "editor", _vault, "a value", out _)!;

        using (AuditLog.AcquireWriteLock(log.Path))
        {
            waiting.Refuse(held.Token);
            Assert.Null(waiting.AgentRecord(held.Token, _vault.Key));

            waiting.Close();

            await Eventually.HoldsAsync(() => waiting.AgentRecord(held.Token, _vault.Key) is false, TimeSpan.FromSeconds(30), "the line was not handed back");
            Assert.Equal(UnlockWaitState.Gone, waiting.StateOf(held.Token));
        }

        Assert.Empty(log.Lines());
    }

    [Fact]
    public void Adding_and_ending_each_say_the_list_changed()
    {
        var waiting = new WaitingToUnlock(_clock);
        var changed = 0;
        waiting.Changed += (_, _) => changed++;

        var held = waiting.TryAdd(UnlockWaitKind.Agent, "claude-code", _vault, "a value", out _)!;
        waiting.Refuse(held.Token);
        waiting.Refuse(held.Token);

        Assert.Equal(2, changed);
    }
}
