using System.Collections.Concurrent;
using Keypaste.Core.Approval;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// At the gate, a request that arrives while a card is up waits its turn in the one line and is asked in order, its
/// window starting only on its turn; it leaves the line once withdrawn, a lock emptying it, and the line holds no more
/// than its bounds.
/// </summary>
[Trait("Level", "Unit")]
public sealed class WaitingTurnTests : IDisposable
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private readonly ManualClock _clock = new();
    private readonly TurnChannel _channel = new();
    private readonly PromptTurns _turns = new();
    private readonly ApprovalGate _gate;

    public WaitingTurnTests() => _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default, _turns);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _gate.Dispose();

    private static ApprovalPrompt Prompt(string entry) => ApprovalPrompt.For("Claude Code", new EntryName("env/dev", entry), "password", "deploy");

    private Task Queued(int count) => Eventually.HoldsAsync(() => _turns.Waiting == count, _wait, $"the queue never held {count} waiting requests");

    private Task<ApprovalAnswer> Ask(string entry, string? asker = "agent\0claude-code", CancellationToken? token = null) =>
        _gate.AskAsync($"{entry}|password", Prompt(entry), token ?? Token, asker).AsTask();

    [Fact]
    public async Task Two_requests_of_one_agent_are_each_prompted_in_the_order_they_came()
    {
        var first = Ask("FIRST");
        await _channel.ShownAsync(1);
        var second = Ask("SECOND");
        await Queued(1);

        Assert.Equal(["env/dev/FIRST"], _channel.Shown);

        _channel.Answer(0, ApprovalAnswer.ApprovedOnce);
        await _channel.ShownAsync(2);
        _channel.Answer(1, ApprovalAnswer.ApprovedOnce);

        Assert.Equal((ApprovalAnswer.ApprovedOnce, ApprovalAnswer.ApprovedOnce), (await first.WaitAsync(_wait, Token), await second.WaitAsync(_wait, Token)));
        Assert.Equal(["env/dev/FIRST", "env/dev/SECOND"], _channel.Shown);
    }

    [Fact]
    public async Task The_queue_says_each_time_a_request_starts_or_stops_waiting_so_a_prompt_can_say_which_it_is()
    {
        var changes = 0;
        _turns.Changed += (_, _) => Interlocked.Increment(ref changes);
        var first = Ask("FIRST");
        await _channel.ShownAsync(1);
        var second = Ask("SECOND");
        await Queued(1);
        var joined = Volatile.Read(ref changes);

        _channel.Answer(0, ApprovalAnswer.Denied);
        await _channel.ShownAsync(2);
        _channel.Answer(1, ApprovalAnswer.Denied);
        await Task.WhenAll(first, second).WaitAsync(_wait, Token);

        Assert.True(joined >= 1, "the queue said nothing as a request joined it");
        await Eventually.HoldsAsync(() => Volatile.Read(ref changes) >= joined + 2, _wait, "the queue said nothing as each turn was handed on");
        Assert.Equal(0, _turns.Waiting);
    }

    [Fact]
    public async Task A_withdrawn_request_leaves_the_queue_and_is_never_shown()
    {
        var first = Ask("FIRST");
        await _channel.ShownAsync(1);
        using var withdraw = new CancellationTokenSource();
        var second = Ask("SECOND", token: withdraw.Token);
        await Queued(1);

        await withdraw.CancelAsync();

        Assert.Equal(ApprovalAnswer.Cancelled, await second.WaitAsync(_wait, Token));
        _channel.Answer(0, ApprovalAnswer.Denied);
        await first.WaitAsync(_wait, Token);

        var third = Ask("THIRD");
        await _channel.ShownAsync(2);

        Assert.Equal(["env/dev/FIRST", "env/dev/THIRD"], _channel.Shown);
        _channel.Answer(1, ApprovalAnswer.Denied);
        await third.WaitAsync(_wait, Token);
    }

    /// <summary>A prompt nobody answers times out in its own window, which starts when it shows, and the next takes the turn.</summary>
    [Fact]
    public async Task A_prompt_that_times_out_hands_the_turn_to_the_next()
    {
        var first = Ask("FIRST");
        await _channel.ShownAsync(1);
        var second = Ask("SECOND");
        await Queued(1);

        _clock.Advance(ApprovalLimits.Default.Window);

        Assert.Equal(ApprovalAnswer.TimedOut, await first.WaitAsync(_wait, Token));
        await _channel.ShownAsync(2);
        _channel.Answer(1, ApprovalAnswer.ApprovedOnce);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await second.WaitAsync(_wait, Token));
    }

    /// <summary>A lock withdraws every request through the token each was asked under, which empties the queue.</summary>
    [Fact]
    public async Task A_lock_empties_the_queue()
    {
        using var lockNow = new CancellationTokenSource();
        var first = Ask("FIRST", token: lockNow.Token);
        await _channel.ShownAsync(1);
        var waiting = new[] { Ask("SECOND", token: lockNow.Token), Ask("THIRD", "agent\0cursor", lockNow.Token) };
        await Queued(2);

        await lockNow.CancelAsync();

        Assert.All(await Task.WhenAll(waiting).WaitAsync(_wait, Token), answer => Assert.Equal(ApprovalAnswer.Cancelled, answer));
        Assert.Equal(ApprovalAnswer.Cancelled, await first.WaitAsync(_wait, Token));
        Assert.Single(_channel.Shown);
    }

    [Fact]
    public async Task No_asker_has_more_than_its_bound_in_the_line_and_a_request_naming_none_never_waits()
    {
        var first = Ask("FIRST");
        await _channel.ShownAsync(1);
        using var end = new CancellationTokenSource();
        List<Task<ApprovalAnswer>> waiting = [.. Enumerable.Range(1, WaitingRequests.MaximumPerAsker - 1).Select(index => Ask($"WAITING{index}", token: end.Token))];
        var other = Ask("OTHER", "agent\0cursor", end.Token);
        await Queued(WaitingRequests.MaximumPerAsker);

        Assert.Equal(ApprovalAnswer.Busy, await Ask("ONE-TOO-MANY").WaitAsync(_wait, Token));
        Assert.Equal(ApprovalAnswer.Busy, await Ask("NAMELESS", asker: null).WaitAsync(_wait, Token));
        Assert.False(other.IsCompleted);

        await end.CancelAsync();
        await Task.WhenAll([.. waiting, other]).WaitAsync(_wait, Token);
        _channel.Answer(0, ApprovalAnswer.Denied);
        await first.WaitAsync(_wait, Token);
    }

    [Fact]
    public async Task The_line_holds_at_most_its_bound_in_all_whoever_asks()
    {
        var first = Ask("FIRST", "agent\0a0");
        await _channel.ShownAsync(1);
        using var end = new CancellationTokenSource();
        List<Task<ApprovalAnswer>> waiting = [.. Enumerable.Range(1, WaitingRequests.MaximumInLine - 1).Select(index => Ask($"WAITING{index}", $"agent\0a{index}", end.Token))];
        await Queued(WaitingRequests.MaximumInLine - 1);

        Assert.Equal(ApprovalAnswer.Busy, await Ask("ONE-TOO-MANY", "agent\0new").WaitAsync(_wait, Token));

        await end.CancelAsync();
        await Task.WhenAll(waiting).WaitAsync(_wait, Token);
        _channel.Answer(0, ApprovalAnswer.Denied);
        await first.WaitAsync(_wait, Token);
    }

    /// <summary>A request's window starts on its turn: time it spends waiting behind another card never counts against it.</summary>
    [Fact]
    public async Task A_waiting_request_gets_its_whole_window_once_its_turn_comes()
    {
        var first = Ask("FIRST");
        await _channel.ShownAsync(1);
        var second = Ask("SECOND", "agent\0cursor");
        await Queued(1);

        _clock.Advance(ApprovalLimits.Default.Window - TimeSpan.FromSeconds(1));
        _channel.Answer(0, ApprovalAnswer.Denied);
        await first.WaitAsync(_wait, Token);
        await _channel.ShownAsync(2);

        _clock.Advance(ApprovalLimits.Default.Window - TimeSpan.FromSeconds(1));
        Assert.False(second.IsCompleted, "the waiting request's window ran while it waited");

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ApprovalAnswer.TimedOut, await second.WaitAsync(_wait, Token));
    }

    /// <summary>Stepping to a waiting card starts its turn, and its window, while the card stepped from keeps running its own.</summary>
    [Fact]
    public async Task Stepping_to_a_waiting_card_starts_its_turn()
    {
        var first = Ask("FIRST");
        await _channel.ShownAsync(1);
        var second = Ask("SECOND", "agent\0cursor");
        await Queued(1);

        Assert.True(_turns.Step(1));
        await _channel.ShownAsync(2);
        Assert.Equal((2, 2), _turns.PlaceOf(_turns.Current!));

        _channel.Answer(1, ApprovalAnswer.ApprovedOnce);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await second.WaitAsync(_wait, Token));
        Assert.Equal((1, 1), _turns.PlaceOf(_turns.Current!));

        _clock.Advance(ApprovalLimits.Default.Window);
        Assert.Equal(ApprovalAnswer.TimedOut, await first.WaitAsync(_wait, Token));
    }

    /// <summary>A card held after its request ended stays shown, so the next waits, until it is dismissed.</summary>
    [Fact]
    public async Task A_held_card_stays_until_dismissed_and_then_the_next_takes_its_turn()
    {
        _channel.Holding = _turns;
        var first = Ask("FIRST");
        await _channel.ShownAsync(1);
        var second = Ask("SECOND", "agent\0cursor");
        await Queued(1);

        _clock.Advance(ApprovalLimits.Default.Window);
        Assert.Equal(ApprovalAnswer.TimedOut, await first.WaitAsync(_wait, Token));

        var held = _turns.Current!;
        Assert.True(held.IsHeld);
        Assert.Equal((1, 2), _turns.PlaceOf(held));
        Assert.Single(_channel.Shown);

        _turns.Dismiss(held);
        await _channel.ShownAsync(2);
        _channel.Answer(1, ApprovalAnswer.Denied);
        Assert.Equal(ApprovalAnswer.Denied, await second.WaitAsync(_wait, Token));
    }

    /// <summary>A request waiting behind the same one, which the person refuses, is held back by that refusal and not shown.</summary>
    [Fact]
    public async Task A_refusal_holds_back_the_same_request_waiting_behind_it()
    {
        var first = Ask("SAME");
        await _channel.ShownAsync(1);
        var again = Ask("SAME");
        await Queued(1);

        _channel.Answer(0, ApprovalAnswer.Denied);

        Assert.Equal(ApprovalAnswer.Denied, await first.WaitAsync(_wait, Token));
        Assert.Equal(ApprovalAnswer.Cooldown, await again.WaitAsync(_wait, Token));
        Assert.Single(_channel.Shown);
    }

    /// <summary>A channel whose prompts the test answers one by one, in the order they were shown.</summary>
    private sealed class TurnChannel : IApprovalChannel
    {
        private readonly ConcurrentQueue<string> _shown = [];
        private readonly ConcurrentDictionary<int, TaskCompletionSource<ApprovalAnswer>> _answers = [];

        internal IReadOnlyList<string> Shown => [.. _shown];

        /// <summary>The line to hold a card on once its request ends unanswered, as the desktop's cards are; null holds none.</summary>
        internal PromptTurns? Holding { get; set; }

        public async ValueTask<ApprovalAnswer> AskAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            var answer = _answers.GetOrAdd(_shown.Count, _ => new TaskCompletionSource<ApprovalAnswer>(TaskCreationOptions.RunContinuationsAsynchronously));
            var entry = PromptTurns.Asking;
            _shown.Enqueue(prompt.Entry);

            try
            {
                return await answer.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (Holding is { } line && entry is not null)
            {
                line.Hold(entry);
                throw;
            }
        }

        internal void Answer(int index, ApprovalAnswer answer) =>
            _answers.GetOrAdd(index, _ => new TaskCompletionSource<ApprovalAnswer>(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(answer);

        internal Task ShownAsync(int count) =>
            Eventually.HoldsAsync(() => _shown.Count >= count, _wait, () => $"only {_shown.Count} of {count} prompts were shown");
    }
}
