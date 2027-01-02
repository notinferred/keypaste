using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What the person allowed once is given, run, saved or changed once, however often the agent repeats it: a real vault, the owner's own
/// authority and log, and only the person and the clock are fakes (THREATS.md T-11).
/// </summary>
[Trait("Level", "Integration")]
public sealed class RepeatedReleaseTests : IDisposable
{
    private readonly DecidingOwner _owner = new();

    public void Dispose() => _owner.Dispose();

    /// <summary>A value that started on its way counts as given even if no receipt comes, since nobody can tell it didn't arrive.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("run")]
    public async Task A_repeat_after_a_lost_receipt_gets_the_status_only(string request)
    {
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;
        var (decision, method, release) = await AskAsync(request);
        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (decision, method));
        Assert.Null(release!.Start());

        var repeated = await AskAsync(request);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Repeated, null), repeated);
        Assert.Equal(("repeated", 1), (_owner.Log.LastMethod, _owner.Person.Shown));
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

    [Theory]
    [InlineData("save")]
    [InlineData("change")]
    public async Task A_repeat_after_a_save_or_a_change_is_told_how_it_ended_and_makes_nothing(string request)
    {
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;
        var first = await AskAsync(request);

        for (var repeat = 0; repeat < 3; repeat++)
        {
            Assert.Equal(first, await AskAsync(request));
        }

        Assert.Equal((AuditDecision.Granted, 1, 1), (first.Decision, _owner.Writes, _owner.Person.Shown));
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

    private async Task<(AuditDecision Decision, AuditMethod Method, IRelease? Release)> AskAsync(string request)
    {
        switch (request)
        {
            case "read":
                var read = await _owner.ReadAsync("Work/Northwind");
                return (read.Decision, read.Method, read.Release);
            case "run":
                var run = await _owner.RunAsync("shop", ["STRIPE_KEY"]);
                return (run.Release is null ? AuditDecision.Denied : AuditDecision.Granted, run.Method, run.Release);
            case "save":
                var saved = await _owner.SaveItemAsync("Work/Northwind");
                return (saved.Decision, saved.Method, null);
            default:
                var changed = await _owner.ChangeItemAsync("Work/Northwind");
                return (changed.Decision, changed.Method, null);
        }
    }
}
