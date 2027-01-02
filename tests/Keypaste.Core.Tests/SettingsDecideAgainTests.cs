using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A request that waits for the person is decided again when what agents may do changes: it goes through with no second card, is refused, or
/// waits on as it was. Only one of a Deny, an Allow and a changed setting decides it, and what it asks for happens once at most.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SettingsDecideAgainTests : IDisposable
{
    private readonly DecidingOwner _owner = new();

    public void Dispose() => _owner.Dispose();

    /// <summary>A card still up when the setting changes goes away, and the tool's own call gets what it asked for.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("save")]
    [InlineData("edit")]
    [InlineData("run")]
    public async Task Without_asking_lets_a_call_that_waits_go_through_with_no_second_card(string request)
    {
        var asked = AskAsync(request);
        var card = await _owner.Person.NextAsync();

        AllowAll();

        Assert.Equal(AuditMethod.Allowed, (await InTimeAsync(asked)).Method);
        await InTimeAsync(card.Closed.Task);
        Assert.Equal((1, request is "save" or "edit" ? 1 : 0), (_owner.Person.Shown, _owner.Writes));
    }

    /// <summary>A save or an edit whose call ended is carried out at once; a value or a command leaves the list and goes through when the tool asks again.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("save")]
    [InlineData("edit")]
    [InlineData("run")]
    public async Task Without_asking_lets_a_request_whose_call_ended_go_through(string request)
    {
        Assert.Equal(AuditMethod.TimedOut, (await AskAsync(request, waits: false)).Method);
        await _owner.Person.NextAsync();
        var writes = request is "save" or "edit" ? 1 : 0;

        AllowAll();

        await Eventually.HoldsAsync(() => _owner.Writes == writes && _owner.Gate.Open.Count == 0 && _owner.Gate.Waiting is null, _wait, "the setting decided nothing");
        Assert.Equal(AuditMethod.Allowed, (await AskAsync(request)).Method);
        Assert.Equal((1, writes), (_owner.Person.Shown, _owner.Writes));
    }

    [Theory]
    [InlineData("read", true)]
    [InlineData("save", true)]
    [InlineData("edit", true)]
    [InlineData("run", true)]
    [InlineData("type", true)]
    [InlineData("read", false)]
    [InlineData("save", false)]
    [InlineData("edit", false)]
    [InlineData("run", false)]
    [InlineData("type", false)]
    public async Task Never_ends_a_waiting_request_with_the_one_refusal(string request, bool waits)
    {
        var asked = AskAsync(request, waits);
        var card = await _owner.Person.NextAsync();

        if (!waits)
        {
            await asked;
        }

        _owner.Say(AgentAccessTree.Every, AccessRule.Block);

        await InTimeAsync(card.Closed.Task);
        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await InTimeAsync(waits ? asked : AskAsync(request)));
        Assert.Empty(_owner.Gate.Open);
        Assert.Equal((1, 0), (_owner.Person.Shown, _owner.Writes));
    }

    /// <summary>A change that leaves it asking leaves its card and its time alone.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("save")]
    [InlineData("type")]
    [InlineData("edit")]
    [InlineData("run")]
    public async Task A_request_that_still_asks_stays_as_it_is(string request)
    {
        var asked = AskAsync(request);
        var card = await _owner.Person.NextAsync();

        _owner.Say(AgentAccessTree.Every, AccessRule.Block, _owner.ItemAt("LEDGER_KEY"));
        _owner.Say(AgentAccessTree.Every, AccessRule.Allow, agent: "codex");

        Assert.False(card.Closed.Task.IsCompleted);
        card.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal(AuditMethod.Prompt, (await InTimeAsync(asked)).Method);
        Assert.Equal(1, _owner.Person.Shown);
    }

    /// <summary>A value the person has to type can't go through on a setting, so its card stays.</summary>
    [Fact]
    public async Task Without_asking_leaves_a_value_the_person_types_waiting()
    {
        var asked = AskAsync("type");
        var card = await _owner.Person.NextAsync();

        AllowAll();

        Assert.False(card.Closed.Task.IsCompleted);
        card.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal((AuditMethod.Prompt, 1), ((await InTimeAsync(asked)).Method, _owner.Writes));
    }

    /// <summary>The question says whether an Allow is enough for it, so a screen never promises that what is the person's each time goes through.</summary>
    [Theory]
    [InlineData("read", true)]
    [InlineData("save", true)]
    [InlineData("edit", true)]
    [InlineData("run", true)]
    [InlineData("type", false)]
    [InlineData("replace", false)]
    [InlineData("hidden", false)]
    public async Task A_question_says_whether_an_allow_is_enough_for_it(string request, bool isEnough)
    {
        if (request == "hidden")
        {
            _owner.Hide(_owner.ItemAt("HIDDEN_KEY"));
        }

        Task asked = request switch
        {
            "replace" => _owner.SaveAsync("shop", "STRIPE_KEY"),
            "hidden" => _owner.SaveAsync("shop", "HIDDEN_KEY"),
            _ => AskAsync(request),
        };
        var card = await _owner.Person.NextAsync();
        Assert.Equal(isEnough, card.Question.CanGoThrough);

        AllowAll();

        if (isEnough)
        {
            await InTimeAsync(asked);
            return;
        }

        Assert.False(card.Closed.Task.IsCompleted);
        card.Answer(ApprovalAnswer.Denied);
        await InTimeAsync(asked);
    }

    /// <summary>A question past its hour, or whose vault locked, isn't carried out by a setting that comes after.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_save_that_ran_out_or_was_locked_never_goes_through(bool isLocked)
    {
        await AskAsync("save", waits: false);
        var card = await _owner.Person.NextAsync();

        if (isLocked)
        {
            _owner.Lock();
            await InTimeAsync(card.Closed.Task);
        }
        else
        {
            await EndCardAsync(card);
            _owner.Clock.Advance(ApprovalLimits.Default.KeptFor);
        }

        AllowAll();

        await Eventually.HoldsAsync(() => _owner.Gate.Open.Count == 0, _wait, "it stayed on the list");
        Assert.Equal(0, _owner.Writes);
    }

    /// <summary>The setting comes as the person answers: whichever was first decides it, and it is saved once at most.</summary>
    [Theory]
    [InlineData(ApprovalAnswer.ApprovedOnce)]
    [InlineData(ApprovalAnswer.Denied)]
    public async Task An_answer_given_first_is_what_counts(ApprovalAnswer answer)
    {
        var asked = AskAsync("save");
        var card = await _owner.Person.NextAsync();

        card.Answer(answer);
        var said = await InTimeAsync(asked);
        AllowAll();

        Assert.Equal(answer == ApprovalAnswer.Denied ? NothingGiven.Method : AuditMethod.Prompt, said.Method);
        Assert.Equal(answer == ApprovalAnswer.Denied ? 0 : 1, _owner.Writes);
    }

    [Theory]
    [InlineData(ApprovalAnswer.ApprovedOnce)]
    [InlineData(ApprovalAnswer.Denied)]
    public async Task An_answer_given_after_the_setting_decided_changes_nothing(ApprovalAnswer answer)
    {
        var asked = AskAsync("save");
        var card = await _owner.Person.NextAsync();

        AllowAll();
        card.Answer(answer);

        Assert.Equal(AuditMethod.Allowed, (await InTimeAsync(asked)).Method);
        Assert.Equal(AuditMethod.Allowed, (await AskAsync("read")).Method);
        Assert.Equal((1, 1), (_owner.Writes, _owner.Person.Shown));
    }

    /// <summary>After a Deny, a setting that lets the same request through ends the pause, a command's and a save's too.</summary>
    [Theory]
    [InlineData("read")]
    [InlineData("save")]
    [InlineData("edit")]
    [InlineData("run")]
    public async Task A_setting_that_allows_the_request_ends_the_pause_after_a_deny(string request)
    {
        var asked = AskAsync(request);
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.Denied);
        Assert.Equal((NothingGiven.Method, NothingGiven.Reason), await InTimeAsync(asked));

        AllowAll();

        Assert.Equal(AuditMethod.Allowed, (await AskAsync(request)).Method);
        Assert.Equal(1, _owner.Person.Shown);
    }

    /// <summary>A setting that still asks is no answer to what the person refused, so the pause holds.</summary>
    [Fact]
    public async Task A_setting_that_still_asks_leaves_the_pause()
    {
        var asked = AskAsync("run");
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.Denied);
        await InTimeAsync(asked);

        _owner.Say(AgentAccessTree.Every, AccessRule.Allow, agent: "codex");

        Assert.Equal(AuditMethod.Cooldown, (await AskAsync("run")).Method);
        Assert.Equal(1, _owner.Person.Shown);
    }

    /// <summary>An allow given on a card, or a setting, lasts until the value leaves: a Never set before it does stops it at either step.</summary>
    [Theory]
    [InlineData("read", true, true)]
    [InlineData("read", true, false)]
    [InlineData("read", false, true)]
    [InlineData("run", true, true)]
    [InlineData("run", true, false)]
    [InlineData("run", false, false)]
    public async Task A_never_set_after_the_answer_stops_what_was_not_sent(string request, bool asksFirst, bool isSent)
    {
        if (!asksFirst)
        {
            AllowAll();
        }

        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;
        var (release, id) = request == "run"
            ? await _owner.RunAsync("shop", ["STRIPE_KEY"]) is var run ? (run.Release!, run.HandOver!) : default
            : await _owner.ReadAsync("Work/Northwind") is var read ? (read.Release!, read.HandOver!) : default;

        if (isSent)
        {
            Assert.Null(release.Start());
        }

        _owner.Say(AgentAccessTree.Every, AccessRule.Block);

        var stopped = isSent ? await _owner.HandOverAsync(id) is var kept ? (kept.Allowed, kept.Method, kept.Reason) : default : release.Start() is { } stop ? (false, stop.Method, stop.Reason) : (true, default, string.Empty);
        Assert.Equal((false, NothingGiven.Method, NothingGiven.Reason), stopped);
        Assert.Equal("blocked", _owner.Log.LastMethod);
    }

    /// <summary>Several values allowed together stay back whole when one of them is set to Never before they leave, at either step.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_never_for_one_of_several_values_after_the_yes_stops_them_all(bool isSent)
    {
        _owner.Person.Says = ApprovalAnswer.ApprovedOnce;
        var set = await _owner.SetAsync("Work/Northwind", "username", "password");
        Assert.Equal((2, 1), (set.Fields.Count, _owner.Person.Shown));

        if (isSent)
        {
            Assert.Null(set.Release!.Start());
        }

        _owner.Say(AgentAccessTree.Every, AccessRule.Block, _owner.ItemAt("Northwind") with { Field = RequestSubject.OfField("password") });

        var stopped = isSent ? await _owner.HandOverAsync(set.HandOver!) is var kept ? (kept.Allowed, kept.Method, kept.Reason) : default : set.Release!.Start() is { } stop ? (false, stop.Method, stop.Reason) : (true, default, string.Empty);
        Assert.Equal((false, NothingGiven.Method, NothingGiven.Reason), stopped);
        Assert.Equal("blocked", _owner.Log.LastMethod);
    }

    /// <summary>What a waiting request came to is told once, in the words of what happens next.</summary>
    [Theory]
    [InlineData("save", false, AccessRule.Allow, QuestionEnd.GoesThroughNow)]
    [InlineData("edit", true, AccessRule.Allow, QuestionEnd.GoesThroughNow)]
    [InlineData("read", true, AccessRule.Allow, QuestionEnd.GoesThroughNow)]
    [InlineData("read", false, AccessRule.Allow, QuestionEnd.GoesThroughWhenAskedAgain)]
    [InlineData("run", false, AccessRule.Allow, QuestionEnd.GoesThroughWhenAskedAgain)]
    [InlineData("run", false, AccessRule.Block, QuestionEnd.Refused)]
    [InlineData("type", true, AccessRule.Block, QuestionEnd.Refused)]
    public async Task How_a_waiting_request_ended_is_told(string request, bool waits, AccessRule setting, QuestionEnd end)
    {
        List<QuestionEndedEventArgs> ended = [];
        _owner.Gate.QuestionEnded += (_, each) => ended.Add(each);
        var asked = AskAsync(request, waits);
        var card = await _owner.Person.NextAsync();

        _owner.Say(AgentAccessTree.Every, setting);

        await InTimeAsync(asked);
        Assert.Equal((end, card.Question), Assert.Single(ended) is var told ? (told.End, told.Question) : default);
    }

    [Fact]
    public async Task A_request_nobody_answered_within_its_hour_is_told_as_run_out()
    {
        TaskCompletionSource<QuestionEndedEventArgs> ended = new();
        _owner.Gate.QuestionEnded += (_, each) => ended.TrySetResult(each);
        await AskAsync("read", waits: false);
        var card = await _owner.Person.NextAsync();
        await EndCardAsync(card);
        await Eventually.HoldsAsync(() => _owner.Gate.Open.Count == 1, _wait, "the request isn't on the list");
        Assert.Equal(ApprovalLimits.Default.KeptFor, Assert.Single(_owner.Gate.Open) is var open ? open.Ends - open.Asked : default);

        _owner.Clock.Advance(ApprovalLimits.Default.KeptFor);

        Assert.Equal(QuestionEnd.RanOut, (await InTimeAsync(ended.Task)).End);
    }

    /// <summary>A card put back answers nothing: the request is on the list until the same moment, and opening it again is answered as any other.</summary>
    [Theory]
    [InlineData("read", true)]
    [InlineData("save", true)]
    [InlineData("read", false)]
    [InlineData("save", false)]
    public async Task A_card_put_back_waits_on_the_list_until_the_same_moment(string request, bool waits)
    {
        var asked = AskAsync(request, waits);
        var card = await _owner.Person.NextAsync();
        var first = _owner.Clock.GetUtcNow();
        _owner.Clock.Advance(TimeSpan.FromSeconds(10));

        Assert.True(_owner.Gate.PutBack(card.Question));

        await InTimeAsync(card.Closed.Task);
        await Eventually.HoldsAsync(() => _owner.Gate.Open.Count == 1, _wait, "the request isn't on the list");
        var open = _owner.Gate.Open[0];
        Assert.Equal(first + ApprovalLimits.Default.KeptFor, open.Ends);
        Assert.Equal(waits, !asked.IsCompleted);
        Assert.False(_owner.Gate.PutBack(card.Question));

        var reopened = _owner.Gate.ReopenAsync(open, DecidingOwner.Token).AsTask();
        (await _owner.Person.NextAsync()).Answer(ApprovalAnswer.ApprovedOnce);
        Assert.True(await InTimeAsync(reopened));
        Assert.Equal(AuditMethod.Prompt, (await InTimeAsync(waits ? asked : AskAsync(request))).Method);
        Assert.Equal((2, request == "save" ? 1 : 0), (_owner.Person.Shown, _owner.Writes));
    }

    /// <summary>A call whose card was put back is answered in its own time, and a setting then decides the request as any that waits.</summary>
    [Fact]
    public async Task A_setting_decides_a_request_whose_card_was_put_back()
    {
        var asked = AskAsync("save");
        var card = await _owner.Person.NextAsync();
        Assert.True(_owner.Gate.PutBack(card.Question));
        await Eventually.HoldsAsync(() => _owner.Gate.Open.Count == 1, _wait, "the request isn't on the list");

        AllowAll();

        Assert.Equal((AuditMethod.Allowed, 1), ((await InTimeAsync(asked)).Method, _owner.Writes));
    }

    /// <summary>A whole environment goes on without a key set to Never, which is another question, asked within the first one's hour.</summary>
    [Fact]
    public async Task A_never_for_one_key_of_an_environment_asks_anew_within_the_same_hour()
    {
        await _owner.RunAsync("shop", waits: false);
        var card = await _owner.Person.NextAsync();
        var first = _owner.Clock.GetUtcNow();
        _owner.Clock.Advance(TimeSpan.FromSeconds(20));
        var timers = _owner.Clock.PendingTimers;
        var joined = _owner.RunAsync("shop");
        await Eventually.HoldsAsync(() => _owner.Clock.PendingTimers > timers, _wait, "the call never joined the card");

        _owner.Say(AgentAccessTree.Every, AccessRule.Block, _owner.ItemAt("MAIL_KEY"));

        var anew = await _owner.Person.NextAsync();
        Assert.True(card.Closed.Task.IsCompleted);
        Assert.DoesNotContain("MAIL_KEY", anew.Question.Ask.Keys.Select(key => key.Name));
        Assert.True(_owner.Gate.PutBack(anew.Question));
        await Eventually.HoldsAsync(() => _owner.Gate.Open.Count == 1, _wait, "the request isn't on the list");
        Assert.Equal(first + ApprovalLimits.Default.KeptFor, _owner.Gate.Open[0].Ends);
        AllowAll(but: "MAIL_KEY");
        Assert.Equal(AuditMethod.Allowed, (await InTimeAsync(joined)).Method);
    }

    /// <summary>A hidden key the tool may now see is asked about as any other, and only then can the person allow it.</summary>
    [Fact]
    public async Task A_hidden_key_the_tool_may_now_see_is_asked_anew()
    {
        var before = _owner.Rules.Rules;
        _owner.Hide(_owner.ItemAt("HIDDEN_KEY"));
        var asked = _owner.SaveAsync("shop", "HIDDEN_KEY");
        var card = await _owner.Person.NextAsync();
        Assert.True(card.Question.Ask.HiddenKeyExists);

        _owner.Change(_ => before);

        var anew = await _owner.Person.NextAsync();
        Assert.True(card.Closed.Task.IsCompleted);
        Assert.Equal((false, true), (anew.Question.Ask.HiddenKeyExists, anew.Question.Ask.KeyHasValue));
        anew.Answer(ApprovalAnswer.ApprovedOnce);
        Assert.Equal((AuditMethod.Prompt, 1), ((await InTimeAsync(asked)).Method, _owner.Writes));
    }

    /// <summary>A setting changed between the request's judgement and its card is found before the card, so none is shown.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_setting_changed_as_the_card_goes_up_decides_it_first(bool waits)
    {
        _owner.Person.Says = ApprovalAnswer.Denied;
        _owner.AsItIsAsked = () => AllowAll();

        Assert.Equal(AuditMethod.Allowed, (await AskAsync("save", waits)).Method);
        Assert.Equal((0, 1), (_owner.Person.Shown, _owner.Writes));
    }

    /// <summary>A request still waiting for its turn is decided too, so its card never comes up.</summary>
    [Fact]
    public async Task A_request_behind_another_card_is_decided_before_its_turn()
    {
        var first = AskAsync("type");
        var card = await _owner.Person.NextAsync();
        var second = AskAsync("read");
        await Eventually.HoldsAsync(() => _owner.Gate.InLine == 2, _wait, "the second request never joined the line");

        AllowAll();

        Assert.Equal(AuditMethod.Allowed, (await InTimeAsync(second)).Method);
        card.Answer(ApprovalAnswer.Denied);
        await InTimeAsync(first);
        Assert.Equal(1, _owner.Person.Shown);
    }

    /// <summary>An owner that lists nothing decides its card again too, and one asked anew has only the time the first one had left.</summary>
    [Fact]
    public async Task An_owner_without_a_list_decides_its_card_again_in_the_time_it_had()
    {
        _owner.Gate.KeepsUnanswered = false;
        var asked = _owner.RunAsync("shop");
        await _owner.Person.NextAsync();
        _owner.Clock.Advance(ApprovalLimits.Default.Window - TimeSpan.FromSeconds(5));

        _owner.Say(AgentAccessTree.Every, AccessRule.Block, _owner.ItemAt("MAIL_KEY"));
        await _owner.Person.NextAsync();
        await Eventually.HoldsAsync(() => _owner.Clock.PendingTimers > 0, _wait, "the second card counts no time");
        _owner.Clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(AuditMethod.TimedOut, (await InTimeAsync(asked)).Method);
    }

    /// <summary>The person and a setting at the same instant, many times over: one of them decides it, and it is saved once or not at all.</summary>
    [Theory]
    [InlineData(ApprovalAnswer.ApprovedOnce)]
    [InlineData(ApprovalAnswer.Denied)]
    public async Task An_answer_and_a_setting_at_once_decide_it_once(ApprovalAnswer answer)
    {
        for (var round = 0; round < 25; round++)
        {
            using DecidingOwner owner = new();
            var asked = owner.SaveAsync("shop", "NEW_KEY");
            var card = await owner.Person.NextAsync();
            using Barrier both = new(2);

            await InTimeAsync(Task.WhenAll(
                Task.Run(() => { both.SignalAndWait(DecidingOwner.Token); card.Answer(answer); }, DecidingOwner.Token),
                Task.Run(() => { both.SignalAndWait(DecidingOwner.Token); owner.Say(AgentAccessTree.Every, AccessRule.Allow); }, DecidingOwner.Token)));

            var said = (await InTimeAsync(asked)).Method;
            Assert.Contains(said, answer == ApprovalAnswer.Denied ? [NothingGiven.Method, AuditMethod.Allowed] : new[] { AuditMethod.Prompt, AuditMethod.Allowed });
            Assert.Equal((said == NothingGiven.Method ? 0 : 1, 1), (owner.Writes, owner.Person.Shown));
        }
    }

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);

    private static Task<T> InTimeAsync<T>(Task<T> task) => task.WaitAsync(_wait, DecidingOwner.Token);

    private static Task InTimeAsync(Task task) => task.WaitAsync(_wait, DecidingOwner.Token);

    private void AllowAll(string? but = null)
    {
        _owner.Say(AgentAccessTree.Every, AccessRule.Allow);

        if (but is not null)
        {
            _owner.Say(AgentAccessTree.Every, AccessRule.Block, _owner.ItemAt(but));
        }
    }

    private async Task EndCardAsync(WaitingCard card)
    {
        await Eventually.HoldsAsync(() => _owner.Clock.PendingTimers > 1, _wait, "the card counts no time");
        _owner.Clock.Advance(ApprovalLimits.Default.Window);
        await InTimeAsync(card.Closed.Task);
    }

    private async Task<(AuditMethod Method, string Reason)> AskAsync(string request, bool waits = true)
    {
        switch (request)
        {
            case "read":
                var read = await _owner.ReadAsync("Work/Northwind", waits: waits);
                return (read.Method, read.Reason);
            case "save":
                var save = await _owner.SaveAsync("shop", "NEW_KEY", waits: waits);
                return (save.Method, save.Reason);
            case "type":
                var typed = await _owner.SaveAsync("shop", "NEW_KEY", value: null, waits: waits);
                return (typed.Method, typed.Reason);
            case "edit":
                var edit = await _owner.ChangeItemAsync("Work/Northwind", waits: waits);
                return (edit.Method, edit.Reason);
            default:
                var run = await _owner.RunAsync("shop", ["STRIPE_KEY"], waits: waits);
                return (run.Method, run.Reason);
        }
    }
}
