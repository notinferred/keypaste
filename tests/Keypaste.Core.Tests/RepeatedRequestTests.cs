using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A person finishes one request without being interrupted by its repeats, and finds each distinct question that waits: at the gate, with a
/// clock the test moves, each rule just before its boundary and at it (THREATS.md T-11).
/// </summary>
[Trait("Level", "Unit")]
public sealed class RepeatedRequestTests : IDisposable
{
    private const string _claude = "claude-code";
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _moment = TimeSpan.FromMilliseconds(1);

    private readonly ManualClock _clock = new();
    private readonly WaitingPerson _person = new();
    private readonly PromptTurns _turns = new();
    private readonly ApprovalGate _gate;

    public RepeatedRequestTests() => _gate = new ApprovalGate(_person, _clock, _turns) { KeepsUnanswered = true };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _gate.Dispose();

    /// <summary>One question, one card, one place and one deadline, however often it is asked and whatever reason or name each attempt gives.</summary>
    [Fact]
    public async Task Fourteen_identical_attempts_are_one_request_that_counts_them()
    {
        await LeaveAsync("KEY");
        var first = Assert.Single(_gate.Open);
        var (asked, ends) = (first.Asked, first.Ends);

        for (var attempt = 2; attempt <= 14; attempt++)
        {
            _clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY", reason: $"reason {attempt}"));
        }

        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Same(first, Assert.Single(_gate.Open));
        Assert.Equal((14, _clock.GetUtcNow() - TimeSpan.FromMinutes(2)), (first.Attempts, first.LastAttempted));
        Assert.Equal((asked, ends), (first.Asked, first.Ends));
        Assert.Equal(1, _person.Shown);

        // Its fourteen attempts took one of the twelve places.
        for (var other = 1; other < 12; other++)
        {
            Assert.NotEqual(ApprovalAnswer.Busy, await AskAsync($"OTHER{other}"));
        }

        Assert.Equal(ApprovalAnswer.Busy, await AskAsync("OTHER12"));
    }

    /// <summary>Two repeats that come for one allow at the same moment: one has it, which ends the request, so the other is a new one with its own card.</summary>
    [Fact]
    public async Task An_allow_goes_to_one_of_two_repeats_that_claim_it_at_once()
    {
        _turns.Limits = ApprovalLimits.Default with { QuietAfterCards = ApprovalLimits.Never };

        for (var round = 0; round < 50; round++)
        {
            var item = $"KEY{round}";
            await AskAsync(item);
            (await _person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
            await AnsweredAsync();
            using var start = new Barrier(2);

            var claims = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(
                () =>
                {
                    start.SignalAndWait(Token);
                    return AskAsync(item);
                },
                Token)));

            Assert.Equal([ApprovalAnswer.ApprovedOnce, ApprovalAnswer.AskedOnly], claims.Order());
            (await _person.NextAsync()).Answer(ApprovalAnswer.Denied);
            await AnsweredAsync();
        }
    }

    /// <summary>Calls that wait on one card: its allow answers one of them, the others are told so without a card, and the same request after them is a new one.</summary>
    [Theory]
    [InlineData("deploy")]
    [InlineData("mail it out")]
    public async Task An_allow_goes_to_one_of_the_calls_that_wait_for_it(string reason)
    {
        for (var round = 1; round <= 20; round++)
        {
            var item = $"KEY{round}";
            var first = AskAsync(item, waits: true);
            var card = await _person.NextAsync();
            Task<ApprovalAnswer>[] others = [AskAsync(item, waits: true, reason: reason), AskAsync(item, waits: true, reason: reason)];

            card.Answer(ApprovalAnswer.ApprovedOnce);

            Assert.Equal([ApprovalAnswer.ApprovedOnce, ApprovalAnswer.Repeated, ApprovalAnswer.Repeated], (await Task.WhenAll([first, .. others]).WaitAsync(_patience, Token)).Order());
            await AnsweredAsync();
            Assert.Equal((2 * round) - 1, _person.Shown);

            Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync(item));
            (await _person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
            await AnsweredAsync();
        }
    }

    /// <summary>The one call that waited gives up just as the person allows it: it has the allow, or the agent's next same request does, and never both.</summary>
    [Fact]
    public async Task An_allow_whose_call_gives_up_is_used_once_all_the_same()
    {
        for (var round = 0; round < 50; round++)
        {
            var item = $"KEY{round}";
            using var call = new CancellationTokenSource();
            var (waited, _) = await AsItIsAllowedAsync(
                item,
                () =>
                {
                    call.Cancel();
                    return Task.FromResult(ApprovalAnswer.Cancelled);
                },
                call.Token);

            Assert.Equal(waited == ApprovalAnswer.ApprovedOnce ? ApprovalAnswer.AskedOnly : ApprovalAnswer.ApprovedOnce, await AskAsync(item));
            await ClearedAsync(waited == ApprovalAnswer.ApprovedOnce);
        }
    }

    /// <summary>An allow given while a call waits is for that call, so the same request that comes a moment later is a new one.</summary>
    [Fact]
    public async Task A_request_that_comes_as_another_is_allowed_takes_nothing_from_it()
    {
        for (var round = 0; round < 50; round++)
        {
            var item = $"KEY{round}";

            Assert.Equal((ApprovalAnswer.ApprovedOnce, ApprovalAnswer.AskedOnly), await AsItIsAllowedAsync(item, () => AskAsync(item), Token));
            await ClearedAsync(hasCard: true);
        }
    }

    /// <summary>The call's time runs out while the gate records the allow it waited for: the call has the allow, which is used up.</summary>
    [Fact]
    public async Task An_allow_given_as_its_call_runs_out_of_time_is_not_lost()
    {
        WatchedClock watched = new(_clock);
        using ApprovalGate gate = new(_person, watched, new PromptTurns()) { KeepsUnanswered = true };
        var waited = AskAsync("KEY", waits: true, gate: gate);
        var card = await _person.NextAsync();

        // The next time the gate reads is as it records the answer, since it counts no time for a card the person has begun.
        _person.Outlooks.Last().IsBegun = true;
        var isContended = false;
        watched.AtNextRead = () =>
        {
            var before = Monitor.LockContentionCount;

            // On another thread, as a timer runs, since this one holds the gate's lock.
            _ = Task.Run(() => _clock.Advance(ApprovalLimits.Default.Window), Token);
            isContended = SpinWait.SpinUntil(() => Monitor.LockContentionCount > before, _patience);
        };
        card.Answer(ApprovalAnswer.ApprovedOnce);

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await waited.WaitAsync(_patience, Token));
        Assert.True(isContended, "the call never came for its answer while it was recorded");
        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY", gate: gate));
    }

    /// <summary>The call that gave the reason the person read has gone: one that waited with another reason goes on to its own card, and the allow waits for the first reason again.</summary>
    [Fact]
    public async Task An_allow_whose_reason_no_waiting_call_gave_is_kept_while_they_go_on()
    {
        using var left = new CancellationTokenSource();
        var deploy = AskAsync("KEY", waits: true, token: left.Token);
        var card = await _person.NextAsync();
        var mail = Call("mail it out");
        var second = AskAsync(mail, question => question);
        await left.CancelAsync();
        Assert.Equal(ApprovalAnswer.Cancelled, await deploy.WaitAsync(_patience, Token));

        card.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal(ApprovalAnswer.SettingsChanged, await second.WaitAsync(_patience, Token));
        second = AskAsync(mail, question => question);
        card = await _person.NextAsync();

        Assert.Equal("mail it out", card.Question.Ask.Reason);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync(Call("deploy"), question => question).WaitAsync(_patience, Token));
        card.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await second.WaitAsync(_patience, Token));
    }

    /// <summary>A setting that changes before a call has come for its allow takes nothing from it: what is released is judged by the new setting on its own.</summary>
    [Fact]
    public async Task A_setting_changed_just_after_an_allow_leaves_it_with_its_call()
    {
        for (var round = 0; round < 50; round++)
        {
            var standing = Standing.Asked;
            var asked = AskAsync(Call("deploy"), question => question with { Standing = () => standing });
            var card = await _person.NextAsync();
            _gate.OpenChanged += Change;
            card.Answer(ApprovalAnswer.ApprovedOnce);

            Assert.Equal(ApprovalAnswer.ApprovedOnce, await asked.WaitAsync(_patience, Token));
            await AnsweredAsync();

            void Change(object? sender, EventArgs e)
            {
                _gate.OpenChanged -= Change;
                standing = new(StandsAs.GoesThrough);
                _gate.SettingsChanged();
            }
        }
    }

    /// <summary>A setting changes as a request arrives, and an identical call has joined it by then: both are judged again, and neither is told its agent stopped waiting.</summary>
    [Fact]
    public async Task A_setting_changed_as_a_request_arrives_is_told_to_each_call_that_joined_it()
    {
        Task<ApprovalAnswer>? second = null;
        var first = AskAsync(Call("deploy"), question => question with
        {
            Standing = () =>
            {
                second ??= AskAsync(Call("deploy"), same => same);
                return new(StandsAs.GoesThrough);
            },
        });

        Assert.Equal(ApprovalAnswer.SettingsChanged, await first.WaitAsync(_patience, Token));
        Assert.Equal(ApprovalAnswer.SettingsChanged, await second!.WaitAsync(_patience, Token));
        Assert.Equal((0, 0), (_person.Shown, _gate.InLine));
    }

    /// <summary>A call's line gives the reason the person read where they answered it, and its own where a changed setting did.</summary>
    [Fact]
    public async Task A_call_has_the_cards_reason_only_from_the_persons_answer()
    {
        var standing = Standing.Asked;
        AgentQuestion Watched(AgentQuestion question) => question with { Standing = () => standing };
        var (deploy, mail) = (Call("deploy"), Call("mail it out"));
        var first = AskAsync(deploy, Watched);
        await _person.NextAsync();
        var second = AskAsync(mail, Watched);

        standing = new(StandsAs.AskedOtherwise);
        _gate.SettingsChanged();
        standing = Standing.Asked;
        Assert.Equal([ApprovalAnswer.SettingsChanged, ApprovalAnswer.SettingsChanged], await Task.WhenAll(first, second).WaitAsync(_patience, Token));
        Assert.Equal("mail it out", mail.Reason);

        first = AskAsync(deploy, Watched);
        (await _person.NextAsync()).Answer(ApprovalAnswer.Denied);
        Assert.Equal(ApprovalAnswer.Denied, await first.WaitAsync(_patience, Token));
        Assert.Equal(ApprovalAnswer.Denied, await AskAsync(mail, Watched).WaitAsync(_patience, Token));
        Assert.Equal("deploy", mail.Reason);
    }

    // Acts on the thread that has just kept the person's allow, mostly before the call that waited for it goes on.
    private async Task<(ApprovalAnswer Waited, ApprovalAnswer Meanwhile)> AsItIsAllowedAsync(string item, Func<Task<ApprovalAnswer>> act, CancellationToken call)
    {
        var asked = AskAsync(item, waits: true, token: call);
        var card = await _person.NextAsync();
        TaskCompletionSource<Task<ApprovalAnswer>> meanwhile = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _gate.OpenChanged += Act;
        card.Answer(ApprovalAnswer.ApprovedOnce);
        return (await asked.WaitAsync(_patience, Token), await (await meanwhile.Task.WaitAsync(_patience, Token)));

        void Act(object? sender, EventArgs e)
        {
            _gate.OpenChanged -= Act;
            meanwhile.SetResult(act());
        }
    }

    private async Task ClearedAsync(bool hasCard)
    {
        if (hasCard)
        {
            (await _person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        }

        await AnsweredAsync();
    }

    /// <summary>A question that another takes the place of, by a repeat that says something else or a changed setting: an allow of the new one is for the calls of both, though one comes to it late.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_call_whose_question_was_replaced_is_answered_with_the_new_one(bool byARepeat)
    {
        var standing = Standing.Asked;
        var (earlier, later) = (Call("deploy"), Call("deploy"));
        var first = AskAsync(earlier, question => question with { Standing = () => standing });
        await _person.NextAsync();
        var second = AskAsync(later, question => question with { Standing = () => standing, Ask = question.Ask with { Folder = byARepeat ? "moved" : "" } });

        if (!byARepeat)
        {
            standing = new(StandsAs.AskedOtherwise);
            _gate.SettingsChanged();
            standing = Standing.Asked;
            Assert.Equal(ApprovalAnswer.SettingsChanged, await second.WaitAsync(_patience, Token));
            second = AskAsync(later, question => question with { Ask = question.Ask with { Folder = "moved" } });
        }

        Assert.Equal(ApprovalAnswer.SettingsChanged, await first.WaitAsync(_patience, Token));
        (await _person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await second.WaitAsync(_patience, Token));

        Assert.Equal(ApprovalAnswer.Repeated, await AskAsync(earlier, question => question with { Ask = question.Ask with { Folder = "moved" } }).WaitAsync(_patience, Token));
        Assert.Equal(2, _person.Shown);
    }

    /// <summary>An allow for an item that changed under its card gives nobody anything, so each call that waited, whatever its reason, goes on to the next card.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_allow_of_what_changed_meanwhile_is_used_by_no_call(bool comesBackInTime)
    {
        var version = "1";
        AgentQuestion Versioned(AgentQuestion question) => question with { ReadVersions = () => version };
        var (deploy, mail) = (Call("deploy"), Call("mail it out"));
        var first = AskAsync(deploy, Versioned);
        var card = await _person.NextAsync();
        var second = AskAsync(mail, Versioned);
        version = "2";
        card.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal([ApprovalAnswer.SettingsChanged, ApprovalAnswer.SettingsChanged], await Task.WhenAll(first, second).WaitAsync(_patience, Token));

        second = AskAsync(mail, Versioned);
        card = await _person.NextAsync();
        first = comesBackInTime ? AskAsync(deploy, Versioned) : first;
        card.Answer(ApprovalAnswer.ApprovedOnce);

        Assert.Equal(ApprovalAnswer.ApprovedOnce, await second.WaitAsync(_patience, Token));
        Assert.Equal(ApprovalAnswer.Repeated, await (comesBackInTime ? first : AskAsync(deploy, Versioned)).WaitAsync(_patience, Token));
        Assert.Equal(2, _person.Shown);
    }

    /// <summary>An allow is for the reason the person read: a call that joined with another one never takes it, and asks for itself.</summary>
    [Fact]
    public async Task An_allow_never_answers_a_repeat_with_another_reason()
    {
        await AskAsync("KEY", reason: "deploy");
        var card = await _person.NextAsync();
        await AskAsync("KEY", reason: "mail it out");
        card.Answer(ApprovalAnswer.ApprovedOnce);
        await AnsweredAsync();

        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY", reason: "mail it out"));
        Assert.Equal("mail it out", (await _person.NextAsync()).Question.Ask.Reason);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync("KEY", reason: "deploy"));
    }

    /// <summary>Another window of the same tool, and another tool, each have a question of their own, and an answer to one gives the others nothing.</summary>
    [Theory]
    [InlineData(_claude)]
    [InlineData("codex")]
    public async Task Another_window_or_tool_has_its_own_question(string other)
    {
        await LeaveAsync("KEY");
        await LeaveAsync("KEY", "two", other);
        Assert.Equal([1, 1], _gate.Open.Select(question => question.Attempts));

        await ReopenedAsync(_gate.Open[0], ApprovalAnswer.ApprovedOnce);

        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY", "two", other));
        Assert.Equal(2, Assert.Single(_gate.Open).Attempts);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync("KEY"));
    }

    /// <summary>A Deny to one window holds nothing back for another, so a program under a tool's name can't have the tool refused.</summary>
    [Fact]
    public async Task A_deny_to_one_window_does_not_hold_the_request_of_another()
    {
        await DenyAsync("KEY", "impostor", isRecognized: false);

        Assert.Equal(ApprovalAnswer.Cooldown, await AskAsync("KEY", "impostor", isRecognized: false));
        Assert.True(await HasCardAsync("KEY", "two"));
    }

    /// <summary>A program keypaste can't recognize is one window under every name it gives, and its request the same one.</summary>
    [Fact]
    public async Task An_unrecognized_tool_that_changes_its_name_joins_its_own_request()
    {
        await LeaveAsync("KEY", tool: "first-name", isRecognized: false);

        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY", tool: "second-name", isRecognized: false));

        Assert.Equal(2, Assert.Single(_gate.Open).Attempts);
        Assert.Equal(1, _person.Shown);
    }

    [Fact]
    public async Task After_a_deny_repeats_are_refused_for_one_minute_and_then_a_card_says_when()
    {
        await DenyAsync("KEY");
        var denied = _clock.GetUtcNow();

        _clock.Advance(TimeSpan.FromMinutes(1) - _moment);
        Assert.Equal(ApprovalAnswer.Cooldown, await AskAsync("KEY", reason: "please"));
        Assert.Equal(TimeSpan.FromMilliseconds(1), _gate.CooldownLeft(UseOf("one", "KEY")));

        _clock.Advance(_moment);
        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY", reason: "please"));
        await _person.NextAsync();
        Assert.Equal(new PastAnswer(IsAllow: false, denied), CardsSaid.Last());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task After_the_set_number_of_denials_it_waits_without_a_card_until_it_is_allowed(int denials)
    {
        _turns.Limits = ApprovalLimits.Default with { QuietAfterDenials = denials, QuietAfterCards = ApprovalLimits.Never };

        for (var denied = 0; denied < denials; denied++)
        {
            await DenyAsync("KEY");
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.False(await HasCardAsync("KEY"));
        Assert.True(await HasCardAsync("OTHER"));

        // Hours change nothing, and an allow does.
        _clock.Advance(TimeSpan.FromHours(5));
        Assert.False(await HasCardAsync("KEY"));
        await ReopenedAsync(_gate.Open.Single(question => ItemOf(question.Question) == "KEY"), ApprovalAnswer.ApprovedOnce);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync("KEY"));
        Assert.True(await HasCardAsync("KEY", reason: "once more"));
        Assert.True(CardsSaid.Last()!.IsAllow);
    }

    /// <summary>Three cards of one recognized tool, denied or left, end its cards for ten minutes in every window of it, and no other tool's.</summary>
    [Fact]
    public async Task After_three_cards_denied_or_left_a_tools_next_requests_wait_without_one()
    {
        await DenyAsync("A", "one");
        await LeaveAsync("B", "two");
        Assert.True(await HasCardAsync("C", "one"));
        await CardLeftAsync();

        Assert.False(await HasCardAsync("D", "three"));
        Assert.True(await HasCardAsync("D", "four", "codex"));

        _clock.Advance(TimeSpan.FromMinutes(10) - _moment);
        Assert.False(await HasCardAsync("E"));
        _clock.Advance(_moment);
        Assert.True(await HasCardAsync("F"));
    }

    /// <summary>A card its agent takes back or leaves behind before the person answered counts as one left, so asking anew brings no more of them.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task A_card_its_agent_withdraws_counts_as_one_left(bool isRecognized, bool disconnects)
    {
        for (var card = 0; card < 3; card++)
        {
            using var call = new CancellationTokenSource();
            var asked = AskAsync("KEY", isRecognized: isRecognized, waits: true, token: call.Token);
            await _person.NextAsync();
            _clock.Advance(ApprovalLimits.Default.Window - TimeSpan.FromSeconds(1));

            if (disconnects)
            {
                _gate.EndOpen("one");
            }
            else
            {
                await call.CancelAsync();
            }

            Assert.Equal(ApprovalAnswer.Cancelled, await asked.WaitAsync(_patience, Token));
            await AnsweredAsync();
        }

        Assert.False(await HasCardAsync("KEY", isRecognized: isRecognized));
        Assert.False(await HasCardAsync("OTHER", isRecognized: isRecognized));
        Assert.Equal(3, _person.Shown);
    }

    /// <summary>A repeat whose card would say something else takes the place of the card up, which then counts as one left, so changing it brings no more of them.</summary>
    [Fact]
    public async Task A_card_a_changed_repeat_replaces_counts_as_one_left()
    {
        for (var card = 1; card <= 3; card++)
        {
            await AskAsync("KEY", folder: $"folder-{card}");
            await _person.NextAsync();
        }

        await AskAsync("KEY", folder: "folder-4");

        await Eventually.HoldsAsync(() => _gate.Open.Count == 1 && _gate.InLine == 0, _patience, "the fourth never reached the list");
        Assert.Equal((4, 3), (_gate.Open[0].Attempts, _person.Shown));
    }

    /// <summary>A reload takes a card down by nobody's choice, so it isn't one the person left, even where it ends the call with it.</summary>
    [Fact]
    public async Task A_card_a_reload_ends_counts_for_nothing()
    {
        for (var card = 0; card < 4; card++)
        {
            using var reload = new CancellationTokenSource();
            Task<ApprovalAnswer> asked;

            using (ExecutionContext.SuppressFlow())
            {
                asked = Task.Run(
                    () =>
                    {
                        Withdrawals.AddOwner(reload.Token);
                        return AskAsync("KEY", waits: true, token: reload.Token);
                    },
                    Token);
            }

            await _person.NextAsync();
            await reload.CancelAsync();
            Assert.Equal(ApprovalAnswer.Cancelled, await asked.WaitAsync(_patience, Token));
            await AnsweredAsync();
        }

        Assert.Equal(4, _person.Shown);
    }

    /// <summary>The first of three cards counts for ten minutes and no longer.</summary>
    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public async Task Only_cards_within_ten_minutes_count(int past, bool hasCard)
    {
        await DenyAsync("A");
        _clock.Advance(TimeSpan.FromMinutes(5));
        await DenyAsync("B");
        _clock.Advance(TimeSpan.FromMinutes(5) + (past * _moment));
        await DenyAsync("C");

        Assert.Equal(hasCard, await HasCardAsync("D"));
    }

    [Theory]
    [InlineData(ApprovalAnswer.ApprovedOnce)]
    [InlineData(ApprovalAnswer.Denied)]
    public async Task An_answer_from_the_list_brings_a_tools_cards_back(ApprovalAnswer answer)
    {
        await LeaveAsync("A");
        await DenyAsync("B");
        await DenyAsync("C");
        Assert.False(await HasCardAsync("D"));

        await ReopenedAsync(_gate.Open[0], answer);

        Assert.True(await HasCardAsync("E"));
    }

    /// <summary>A card counts once: left, opened again from the list and left again, or put back, it is one of the three.</summary>
    [Fact]
    public async Task A_card_counts_once_however_often_it_is_opened()
    {
        await LeaveAsync("A");

        for (var opened = 0; opened < 3; opened++)
        {
            var open = _gate.ReopenAsync(_gate.Open[0], Token).AsTask();
            await _person.NextAsync();
            _clock.Advance(ApprovalLimits.Default.Window);
            Assert.False(await open.WaitAsync(_patience, Token));
        }

        Assert.True(await HasCardAsync("B"));
        Assert.True(_gate.PutBack(_person.LastQuestion!));
        await Eventually.HoldsAsync(() => _gate.Open.Count == 2 && _gate.InLine == 0, _patience, "the card stayed up");

        Assert.True(await HasCardAsync("C"));
        await CardLeftAsync();
        Assert.False(await HasCardAsync("D"));
    }

    /// <summary>Every caller keypaste can't recognize counts as one, so a new name or window brings no more cards, and a recognized tool keeps its own.</summary>
    [Fact]
    public async Task Unrecognized_callers_count_as_one_and_take_no_cards_from_a_recognized_tool()
    {
        await DenyAsync("A", "one", "name-1", isRecognized: false);
        await DenyAsync("A", "two", "name-2", isRecognized: false);
        await DenyAsync("A", "three", _claude, isRecognized: false);

        Assert.False(await HasCardAsync("A", "four", "name-4", isRecognized: false));
        Assert.True(await HasCardAsync("A", "five"));
    }

    /// <summary>A card still in the line once its tool's third went unanswered doesn't come up.</summary>
    [Fact]
    public async Task A_card_behind_the_third_one_steps_aside_into_the_list()
    {
        await DenyAsync("A");
        await DenyAsync("B");
        Assert.True(await HasCardAsync("C"));
        await AskAsync("D");

        await CardLeftAsync();

        await Eventually.HoldsAsync(() => _gate.Open.Count == 2, _patience, "the fourth never reached the list");
        Assert.Equal((3, 0), (_person.Shown, _gate.InLine));
    }

    [Fact]
    public async Task Twelve_wait_in_all_and_the_thirteenth_distinct_one_is_told_keypaste_is_busy()
    {
        foreach (var at in Enumerable.Range(1, 12))
        {
            Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync($"KEY{at}", at % 2 == 0 ? "one" : "two"));
        }

        Assert.Equal(ApprovalAnswer.Busy, await AskAsync("KEY13"));
        Assert.Equal(ApprovalAnswer.Busy, await AskAsync("KEY13", "three", "codex"));
        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY12"));

        // An answer makes room, whether or not its agent has come for it.
        (await _person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        await AnsweredAsync(11);
        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY13"));
        Assert.Equal(ApprovalAnswer.Busy, await AskAsync("KEY14"));
    }

    /// <summary>A program confirmed while its request waits, or no longer, leaves the line as it found it once that request, which its card says otherwise by then, is over.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_request_gives_its_place_back_as_it_took_it(bool isConfirmedFirst)
    {
        var first = AskAsync(Call("deploy"), question => question with { IsConfirmed = isConfirmedFirst });
        await _person.NextAsync();
        var second = AskAsync(Call("deploy"), question => question with { IsConfirmed = !isConfirmedFirst, Ask = question.Ask with { Folder = "moved" } });
        (await _person.NextAsync()).Answer(ApprovalAnswer.Denied);
        Assert.Equal((ApprovalAnswer.SettingsChanged, ApprovalAnswer.Denied), (await first.WaitAsync(_patience, Token), await second.WaitAsync(_patience, Token)));

        Assert.Equal((9, 3), (Enumerable.Range(0, 12).Count(_ => _turns.TryTakePlace(isConfirmed: false)), Enumerable.Range(0, 12).Count(_ => _turns.TryTakePlace(isConfirmed: true))));
    }

    [Fact]
    public async Task A_request_waits_one_hour_from_its_first_arrival()
    {
        await LeaveAsync("KEY");
        var first = Assert.Single(_gate.Open);
        _clock.Advance(TimeSpan.FromHours(1) - ApprovalLimits.Default.Window - _moment);
        await AskAsync("KEY");
        Assert.Equal(2, Assert.Single(_gate.Open).Attempts);

        _clock.Advance(_moment);

        Assert.Empty(_gate.Open);
        Assert.False(await _gate.ReopenAsync(first, Token));
        Assert.True(await HasCardAsync("KEY"));
        Assert.Equal(2, _person.Shown);
    }

    /// <summary>An allow nobody has used is kept for the hour of its request. Once used, the same request with the same reason is a new one: its own card, hour and allow.</summary>
    [Fact]
    public async Task A_used_allow_ends_its_request_and_the_same_one_again_is_new()
    {
        await AskAsync("KEY");
        (await _person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        await AnsweredAsync();
        _clock.Advance(TimeSpan.FromHours(1) - _moment);
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync("KEY"));

        await LeaveAsync("KEY");
        var again = Assert.Single(_gate.Open);
        Assert.Equal((1, TimeSpan.FromHours(1), _clock.GetUtcNow() - ApprovalLimits.Default.Window), (again.Attempts, again.Ends - again.Asked, again.Asked));
        await ReopenedAsync(again, ApprovalAnswer.ApprovedOnce);
        _clock.Advance(TimeSpan.FromHours(1) - ApprovalLimits.Default.Window);
        Assert.True(await HasCardAsync("KEY"));
    }

    /// <summary>A card says what the person last said of the same request, whatever reason it gives now; another window's answer isn't this one's.</summary>
    [Fact]
    public async Task A_card_says_the_latest_of_what_the_person_said_before()
    {
        _turns.Limits = ApprovalLimits.Default with { QuietAfterCards = ApprovalLimits.Never };

        Assert.True(await HasCardAsync("KEY"));
        Assert.Null(CardsSaid.Last());
        await CardLeftAsync();
        await ReopenedAsync(_gate.Open[0], ApprovalAnswer.ApprovedOnce);
        var allowed = _clock.GetUtcNow();
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync("KEY"));
        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.True(await HasCardAsync("KEY", "two"));
        Assert.Null(CardsSaid.Last());
        await CardLeftAsync();

        await DenyAsync("KEY", reason: "once more");
        Assert.Equal(new PastAnswer(IsAllow: true, allowed), CardsSaid.Last());
        var denied = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync("KEY"));
        (await _person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        await AnsweredAsync();
        Assert.Equal(new PastAnswer(IsAllow: false, denied), CardsSaid.Last());
    }

    /// <summary>A setting that ends a refusal doesn't change what the person last said, so the card doesn't name an older allow.</summary>
    [Fact]
    public async Task A_card_says_the_denial_a_setting_has_since_lifted()
    {
        await AskAsync("KEY");
        (await _person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        await AnsweredAsync();
        Assert.Equal(ApprovalAnswer.ApprovedOnce, await AskAsync("KEY"));
        _clock.Advance(TimeSpan.FromMinutes(10));
        await DenyAsync("KEY");
        var denied = _clock.GetUtcNow();

        _gate.ClearCooldowns(_ => true);

        Assert.True(await HasCardAsync("KEY"));
        Assert.Equal(new PastAnswer(IsAllow: false, denied), CardsSaid.Last());
    }

    /// <summary>A changed setting is for what comes after it: what waits keeps its place, its card's time and its hour.</summary>
    [Fact]
    public async Task Settings_changed_while_requests_wait_count_for_new_ones_alone()
    {
        await LeaveAsync("A");
        await LeaveAsync("B");
        await LeaveAsync("C", tool: "codex");
        await AskAsync("UP", tool: "codex");
        await _person.NextAsync();
        await AskAsync("BEHIND", tool: "codex");
        var ends = _gate.Open.Select(question => question.Ends).ToList();

        _turns.Limits = ApprovalLimits.Default with { Window = TimeSpan.FromSeconds(15), KeptFor = TimeSpan.FromMinutes(15), MostWaiting = 3 };

        Assert.Equal(ends, _gate.Open.Select(question => question.Ends));
        Assert.Equal(ApprovalAnswer.Busy, await AskAsync("D"));
        _clock.Advance(TimeSpan.FromSeconds(45) - _moment);
        Assert.Equal(2, _gate.InLine);
        _clock.Advance(_moment);
        await Eventually.HoldsAsync(() => _gate.Open.Count == 4, _patience, "its card outlasted the time it started with");
        await _person.NextAsync();
        Assert.Equal(TimeSpan.FromSeconds(45), _gate.Waiting?.Remaining);
        _clock.Advance(TimeSpan.FromSeconds(45));
        await Eventually.HoldsAsync(() => _gate.Open.Count == 5, _patience, "the card behind it outlasted the time it was asked with");

        foreach (var open in _gate.Open.Take(3).ToList())
        {
            await ReopenedAsync(open, ApprovalAnswer.ApprovedOnce);
        }

        await AskAsync("NEW", tool: "cursor");
        await _person.NextAsync();
        _clock.Advance(TimeSpan.FromSeconds(15));
        await Eventually.HoldsAsync(() => _gate.Open.Count == 3, _patience, "its card outlasted the new time");
        var made = _gate.Open[^1];
        Assert.Equal(TimeSpan.FromMinutes(15), made.Ends - made.Asked);
    }

    [Fact]
    public async Task A_deny_can_refuse_nothing_or_refuse_until_keypaste_locks()
    {
        _turns.Limits = ApprovalLimits.Default with { DenialCooldown = TimeSpan.Zero };
        await DenyAsync("A");
        Assert.True(await HasCardAsync("A"));
        await CardLeftAsync();

        _turns.Limits = ApprovalLimits.Default with { DenialCooldown = ApprovalLimits.UntilLocked };
        await DenyAsync("B");
        _clock.Advance(TimeSpan.FromDays(400));
        Assert.Equal(ApprovalAnswer.Cooldown, await AskAsync("B"));
        Assert.Equal("the same request was refused and can't be asked again until keypaste has been locked", _gate.RefusedLately(UseOf("one", "B")));
    }

    [Fact]
    public async Task Cards_never_stop_where_the_person_set_never()
    {
        _turns.Limits = ApprovalLimits.Default with { QuietAfterCards = ApprovalLimits.Never, QuietAfterDenials = ApprovalLimits.Never };

        for (var denied = 0; denied < 12; denied++)
        {
            await DenyAsync("KEY");
            _clock.Advance(TimeSpan.FromMinutes(1));
        }

        Assert.True(await HasCardAsync("KEY"));
    }

    /// <summary>A tool whose cards stopped has them again for its next request once the person lets it have more, and the ones they refused still count.</summary>
    [Theory]
    [InlineData(ApprovalLimits.Never)]
    [InlineData(5)]
    public async Task More_cards_allowed_bring_a_quiet_tools_cards_back_at_once(int cards)
    {
        await DenyAsync("A");
        await DenyAsync("B");
        await DenyAsync("C");
        Assert.False(await HasCardAsync("D"));

        _turns.Limits = ApprovalLimits.Default with { QuietAfterCards = cards };

        await DenyAsync("E");
        await DenyAsync("F");
        Assert.Equal(cards == ApprovalLimits.Never, await HasCardAsync("G"));
    }

    /// <summary>What each card shown said of the same request before.</summary>
    private IEnumerable<PastAnswer?> CardsSaid => _person.Outlooks.Select(card => card.LastAnswer);

    private static string UseOf(string window, string item) => ApprovalGate.UseOf(window, "read", item);

    private static string ItemOf(AgentQuestion question) => question.Ask.Keys[0].Title;

    private async Task<ApprovalAnswer> AskAsync(string item, string window = "one", string tool = _claude, bool isRecognized = true, string reason = "deploy", bool waits = false, CancellationToken? token = null, string folder = "", ApprovalGate? gate = null)
    {
        LateAsk.Current = new LateAsk(window, finishes: false, $"read {item}", reason) { Call = Deadline.Starting(_clock, ApprovalLimits.Default.Window), AgentWaits = waits };
        var question = CardAnswers.Question(new EntryName("env/dev", item), agent: tool);
        return (await (gate ?? _gate).AskAsync(UseOf(window, item), question with { IsRecognized = isRecognized, IsConfirmed = isRecognized, Ask = question.Ask with { Reason = reason, Folder = folder } }, token ?? Token)).Answer;
    }

    /// <summary>One call of the agent's for one item, which asks again itself when it is told to be judged again.</summary>
    private LateAsk Call(string reason) => new("one", finishes: false, "read KEY", reason) { Call = Deadline.Starting(_clock, ApprovalLimits.Default.Window) };

    private async Task<ApprovalAnswer> AskAsync(LateAsk call, Func<AgentQuestion, AgentQuestion> with)
    {
        LateAsk.Current = call;
        var question = CardAnswers.Question(new EntryName("env/dev", "KEY"), agent: _claude);
        return (await _gate.AskAsync(UseOf("one", "KEY"), with(question with { IsRecognized = true, Ask = question.Ask with { Reason = call.Asked } }), Token)).Answer;
    }

    private async Task DenyAsync(string item, string window = "one", string tool = _claude, bool isRecognized = true, string reason = "deploy")
    {
        var asked = AskAsync(item, window, tool, isRecognized, reason, waits: true);
        (await _person.NextAsync()).Answer(ApprovalAnswer.Denied);
        Assert.Equal(ApprovalAnswer.Denied, await asked.WaitAsync(_patience, Token));
    }

    private async Task LeaveAsync(string item, string window = "one", string tool = _claude, bool isRecognized = true)
    {
        await AskAsync(item, window, tool, isRecognized);
        await _person.NextAsync();
        await CardLeftAsync();
    }

    private async Task CardLeftAsync()
    {
        var before = _gate.Open.Count;
        _clock.Advance(ApprovalLimits.Default.Window);
        await Eventually.HoldsAsync(() => _gate.Open.Count > before, _patience, "the question never reached the list");
    }

    /// <summary>Asks, and says whether a card came up for it rather than a row on the list alone.</summary>
    private async Task<bool> HasCardAsync(string item, string window = "one", string tool = _claude, bool isRecognized = true, string reason = "deploy")
    {
        Assert.Equal(ApprovalAnswer.AskedOnly, await AskAsync(item, window, tool, isRecognized, reason));

        if (_gate.Open.Any(question => question.Window == window && ItemOf(question.Question) == item))
        {
            return false;
        }

        Assert.Equal(item, ItemOf((await _person.NextAsync()).Question));
        return true;
    }

    private async Task ReopenedAsync(OpenQuestion question, ApprovalAnswer answer)
    {
        var opened = _gate.ReopenAsync(question, Token).AsTask();
        (await _person.NextAsync()).Answer(answer);
        Assert.True(await opened.WaitAsync(_patience, Token));
    }

    /// <summary>What the person said has reached the gate, which leaves <paramref name="inLine"/> cards in the line.</summary>
    private Task AnsweredAsync(int inLine = 0) => Eventually.HoldsAsync(() => _gate.InLine == inLine, _patience, "the answer never came");

    /// <summary>The test's clock, which acts once as the gate next reads it.</summary>
    private sealed class WatchedClock(ManualClock clock) : TimeProvider
    {
        private Action? _atNextRead;

        internal Action AtNextRead
        {
            set => _atNextRead = value;
        }

        public override long TimestampFrequency => clock.TimestampFrequency;

        public override DateTimeOffset GetUtcNow()
        {
            Interlocked.Exchange(ref _atNextRead, null)?.Invoke();
            return clock.GetUtcNow();
        }

        public override long GetTimestamp() => clock.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => clock.CreateTimer(callback, state, dueTime, period);
    }
}
