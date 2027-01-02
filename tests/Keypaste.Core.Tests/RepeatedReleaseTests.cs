using Keypaste.Core.Approval;
using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What the person allowed once is given, run, saved or changed once, and the same request after that is a new one of every kind: a real vault, the owner's own
/// authority and log, and only the person and the clock are fakes (THREATS.md T-11).
/// </summary>
[Trait("Level", "Integration")]
public sealed class RepeatedReleaseTests : IDisposable
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);
    private readonly DecidingOwner _owner = new();

    public void Dispose() => _owner.Dispose();

    /// <summary>Once it was done the request is over, so the same one again has its own card, which says the person allowed it before, and only its own allow does it again.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("set")]
    [InlineData("run")]
    [InlineData("save")]
    [InlineData("change")]
    public async Task The_same_request_again_has_its_own_card_and_is_done_only_by_its_own_allow(string request)
    {
        var first = AskAsync(request);
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        var (decision, method, release) = await first;
        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (decision, method));
        Assert.Null(release?.Start());
        var allowed = _owner.Clock.GetUtcNow();
        var writes = _owner.Writes;
        PutBack();
        _owner.Clock.Advance(TimeSpan.FromMinutes(1));

        var again = AskAsync(request);
        var card = await _owner.Person.NextAsync();

        Assert.False(again.IsCompleted);
        Assert.Equal([null, new PastAnswer(IsAllow: true, allowed)], _owner.Person.Outlooks.Select(outlook => outlook.LastAnswer));
        card.Answer(ApprovalAnswer.Denied);
        Assert.Equal((AuditDecision.Denied, writes), ((await again).Decision, _owner.Writes));
    }

    /// <summary>Two calls that wait on one card: one gets what it asked for, and the other the status alone.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("set")]
    [InlineData("run")]
    public async Task Of_two_calls_that_wait_on_one_card_one_is_given_it(string request)
    {
        var first = AskAsync(request);
        var card = await _owner.Person.NextAsync();
        TaskCompletionSource joined = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _owner.Gate.OpenChanged += (_, _) => joined.TrySetResult();
        var second = AskAsync(request);
        await joined.Task.WaitAsync(TimeSpan.FromSeconds(10), DecidingOwner.Token);
        card.Answer(ApprovalAnswer.ApprovedOnce);

        var replies = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10), DecidingOwner.Token);

        Assert.Equal([AuditMethod.Prompt, AuditMethod.Repeated], replies.Select(reply => reply.Method).Order());
        Assert.Single(replies, reply => reply.Release is not null);
        Assert.Equal(1, _owner.Person.Shown);
    }

    /// <summary>Two calls that ask for a stored variable together: an allow goes to the one still there, and the card goes once neither is.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Of_two_calls_for_a_stored_variable_only_one_still_there_counts(bool bothGiveUp)
    {
        // Which of two calls comes for an allow first is chance, so one round alone could miss it going to the one that left.
        var rounds = bothGiveUp ? 1 : 30;

        for (var round = 1; round <= rounds; round++)
        {
            using CancellationTokenSource firstCall = new();
            using CancellationTokenSource secondCall = new();
            var entered = 0;
            Task<ValueReply>? second = null;
            _owner.Gate.OpenChanged += Entered;

            // The first read tells who asks, and the second judges the call, before it is known that the variable has a value.
            _owner.Rules.NextRead = () => _owner.Rules.NextRead = () => second = _owner.ValueAsync("shop", "STRIPE_KEY", call: secondCall.Token);
            var first = _owner.ValueAsync("shop", "STRIPE_KEY", call: firstCall.Token);
            var card = await _owner.Person.NextAsync();
            await Eventually.HoldsAsync(() => Volatile.Read(ref entered) == 2, _patience, "the two never waited on one card");
            _owner.Gate.OpenChanged -= Entered;

            await firstCall.CancelAsync();
            Assert.Null((await first.WaitAsync(_patience, DecidingOwner.Token)).Release);

            if (bothGiveUp)
            {
                await secondCall.CancelAsync();
                await card.Closed.Task.WaitAsync(_patience, DecidingOwner.Token);
            }
            else
            {
                card.Answer(ApprovalAnswer.ApprovedOnce);
                Assert.NotNull((await second!.WaitAsync(_patience, DecidingOwner.Token)).Release);
            }

            await Eventually.HoldsAsync(() => _owner.Gate.InLine == 0, _patience, "a request nobody waits for kept its place");
            Assert.Equal(bothGiveUp ? 0 : round, _owner.Log.Lines().Count(line => line.GetProperty("decision").GetString() == "granted"));
            Assert.Equal(round, _owner.Person.Shown);

            void Entered(object? sender, EventArgs e) => Interlocked.Increment(ref entered);
        }
    }

    /// <summary>Tools end a call on their own after a while, so finding that a value is stored and asking for it take one call's time together.</summary>
    [Fact]
    public async Task A_call_for_a_stored_variable_is_answered_within_one_cards_time()
    {
        var spent = TimeSpan.FromSeconds(40);

        // The first read tells who asks, and the second judges the call, before it is known that the variable has a value.
        _owner.Rules.NextRead = () => _owner.Rules.NextRead = () => _owner.Clock.Advance(spent);
        var asked = _owner.ValueAsync("shop", "STRIPE_KEY");
        await _owner.Person.NextAsync();

        _owner.Clock.Advance(ApprovalLimits.Default.Window - spent);

        Assert.Equal(AuditMethod.TimedOut, (await asked.WaitAsync(_patience, DecidingOwner.Token)).Method);
    }

    /// <summary>Two calls with different reasons wait on one card until a setting lets both through: each line has the reason its own call gave.</summary>
    [Fact]
    public async Task What_a_changed_setting_releases_is_logged_with_each_calls_own_reason()
    {
        var first = _owner.ValueAsync("shop", "STRIPE_KEY", with: request => request with { Reason = "first reason" });
        await _owner.Person.NextAsync();
        TaskCompletionSource joined = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _owner.Gate.OpenChanged += (_, _) => joined.TrySetResult();
        var second = _owner.ValueAsync("shop", "STRIPE_KEY", with: request => request with { Reason = "second reason" });
        await joined.Task.WaitAsync(_patience, DecidingOwner.Token);

        _owner.Say(AgentAccessTree.Every, AccessRule.Allow);

        Assert.All(await Task.WhenAll(first, second).WaitAsync(_patience, DecidingOwner.Token), reply => Assert.Equal(AuditMethod.Allowed, reply.Method));
        Assert.Equal(
            ["first reason", "second reason"],
            _owner.Log.Lines().Where(line => line.GetProperty("decision").GetString() == "granted").Select(line => line.GetProperty("args").GetProperty("reason_excerpt").GetString()).Order(StringComparer.Ordinal));
    }

    /// <summary>A value a setting stopped before it left was never given, so the same request is asked about again.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("run")]
    public async Task A_repeat_of_what_never_left_is_asked_about(string request)
    {
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;
        var before = _owner.Rules.Rules;
        var release = (await AskAsync(request)).Release!;
        _owner.Say(AgentAccessTree.Every, AccessRule.Block);
        Assert.NotNull(release.Start());
        _owner.Change(_ => before);

        Assert.Equal(AuditDecision.Granted, (await AskAsync(request)).Decision);
        Assert.Equal(2, _owner.Person.Shown);
    }

    /// <summary>A save or a change made once the agent's call had ended: its next same call is told how it ended, which ends the request, and the one after it is new.</summary>
    [Theory]
    [InlineData("save")]
    [InlineData("change")]
    public async Task What_was_made_without_a_call_is_told_to_the_next_one_alone(string request)
    {
        Assert.Equal(AuditMethod.TimedOut, (await AskAsync(request, waits: false)).Method);
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        await Eventually.HoldsAsync(() => _owner.Writes == 1, TimeSpan.FromSeconds(10), "it was never made");

        Assert.Equal(AuditDecision.Granted, (await AskAsync(request)).Decision);
        Assert.Equal((1, 1), (_owner.Writes, _owner.Person.Shown));
        PutBack();

        Assert.Equal(AuditMethod.TimedOut, (await AskAsync(request, waits: false)).Method);
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.Denied);
        Assert.Equal((1, 2), (_owner.Writes, _owner.Person.Shown));
    }

    /// <summary>Two identical saves that arrive together are one: one card, one write, and both are told.</summary>
    [Fact]
    public async Task Two_identical_saves_at_once_are_made_once()
    {
        var first = AskAsync("save");
        var card = await _owner.Person.NextAsync();
        var second = AskAsync("save");
        card.Answer(ApprovalAnswer.ApprovedOnce);

        Assert.Equal([AuditDecision.Granted, AuditDecision.Granted], (await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(10), DecidingOwner.Token)).Select(reply => reply.Decision));
        Assert.Equal((1, 1), (_owner.Writes, _owner.Person.Shown));
    }

    /// <summary>What needs no question comes before any of this, so a tool that may read without asking reads again.</summary>
    [Fact]
    public async Task What_goes_through_without_asking_is_given_each_time()
    {
        _owner.Say(AgentAccessTree.Every, AccessRule.Allow);

        for (var repeat = 0; repeat < 3; repeat++)
        {
            Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), await AskAsync("read") is var reply ? (reply.Decision, reply.Method) : default);
        }

        Assert.Equal(0, _owner.Person.Shown);
    }

    /// <summary>A setting that allows a request the person denied twice lets it through, and one that refuses it isn't put on the list.</summary>
    [Theory]
    [InlineData(AccessRule.Allow)]
    [InlineData(AccessRule.Block)]
    public async Task A_changed_setting_comes_before_what_was_denied(AccessRule setting)
    {
        _owner.Person.Says = ApprovalAnswer.Denied;

        for (var denied = 0; denied < 2; denied++)
        {
            await AskAsync("read");
            _owner.Clock.Advance(TimeSpan.FromMinutes(1));
        }

        _owner.Say(AgentAccessTree.Every, setting);
        var reply = await AskAsync("read");

        Assert.Equal(setting == AccessRule.Allow ? (AuditDecision.Granted, AuditMethod.Allowed) : (AuditDecision.Denied, NothingGiven.Method), (reply.Decision, reply.Method));
        Assert.Empty(_owner.Gate.Open);
        Assert.Equal(2, _owner.Person.Shown);
    }

    /// <summary>A lock with two waiting ends two, however often each was asked.</summary>
    [Fact]
    public async Task A_lock_ends_each_waiting_request_once()
    {
        var ended = 0;
        _owner.Gate.Withdrawn += (_, _) => ended++;

        foreach (var field in new[] { "password", "username" })
        {
            for (var attempt = 0; attempt < 7; attempt++)
            {
                await _owner.ReadAsync("Work/Northwind", field, waits: false);
            }
        }

        _owner.Lock();

        Assert.Equal(2, ended);
        Assert.Empty(_owner.Gate.Open);
    }

    /// <summary>What a lock ends is counted by the time it returns, even where the request's own clean-up comes first on another thread.</summary>
    [Fact]
    public async Task A_lock_counts_a_request_whose_clean_up_comes_first()
    {
        var ended = 0;
        _owner.Gate.Withdrawn += (_, _) => ended++;
        await _owner.ReadAsync("Work/Northwind", waits: false);
        await _owner.Person.NextAsync();
        _owner.Clock.Advance(ApprovalLimits.Default.Window);
        await Eventually.HoldsAsync(() => _owner.Gate.Open.Count == 1, _patience, "the request never waited without its card");
        var question = _owner.Gate.Open[0];
        using var first = question.Ended.Register(() => Task.Run(question.End, CancellationToken.None).GetAwaiter().GetResult());

        _owner.Lock();

        Assert.Equal(1, ended);
    }

    // An item marked as expired has nothing to change, so the person takes the mark off first.
    private void PutBack()
    {
        Assert.True(_owner.Vault.SetExpiry(new EntryName("Work", "Northwind"), _owner.Clock.GetUtcNow().AddYears(1)));
        _owner.Vault.Save();
    }

    private async Task<(AuditDecision Decision, AuditMethod Method, IRelease? Release)> AskAsync(string request, bool waits = true)
    {
        switch (request)
        {
            case "read":
                var read = await _owner.ReadAsync("Work/Northwind");
                return (read.Decision, read.Method, read.Release);
            case "run":
                var run = await _owner.RunAsync("shop", ["STRIPE_KEY"]);
                return (run.Release is null ? AuditDecision.Denied : AuditDecision.Granted, run.Method, run.Release);
            case "set":
                var set = await _owner.SetAsync("Work/Northwind", "password", "username");
                return (set.Decision, set.Method, set.Release);
            case "save":
                var saved = await _owner.SaveItemAsync("Work/Northwind", waits: waits);
                return (saved.Decision, saved.Method, null);
            default:
                var changed = await _owner.ChangeItemAsync("Work/Northwind", ItemChangeRules.MarkExpired, waits: waits);
                return (changed.Decision, changed.Method, null);
        }
    }
}
