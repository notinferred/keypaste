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
