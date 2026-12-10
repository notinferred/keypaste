using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What keypaste decides about a request for a value before anybody is asked, how long a Use once value waits and for whom, and that
/// the gate counts only an answer the prompt offered.
/// </summary>
[Trait("Level", "Unit")]
public sealed class ValueRequestRulesTests
{
    private static readonly DateTimeOffset _deniedAt = new(2026, 12, 5, 14, 2, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void A_blocked_category_is_refused_unasked_whatever_holds_the_value()
    {
        foreach (var holding in Enum.GetValues<ValueHolding>())
        {
            var plan = ValueRequestRules.Plan(ValueRequester.Agent, false, "dev", holding, CategoryRule.Block, runs: true, deniedAt: null);

            Assert.Equal((ValueStep.Refuse, AuditMethod.Blocked), (plan.Step, plan.Method));
        }
    }

    [Fact]
    public void A_name_denied_in_this_unlock_is_refused_unasked_naming_when_until_the_vault_locks()
    {
        var plan = ValueRequestRules.Plan(ValueRequester.Agent, false, "dev", ValueHolding.Missing, CategoryRule.Ask, runs: true, _deniedAt);

        Assert.Equal((ValueStep.Refuse, AuditMethod.NameDenied), (plan.Step, plan.Method));
        Assert.Contains(ValueRequestRules.DeniedUntilLock, plan.Refusal, StringComparison.Ordinal);
        Assert.Contains(_deniedAt.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), plan.Refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_held_value_is_released_as_a_request_for_its_field()
    {
        var plan = ValueRequestRules.Plan(ValueRequester.Agent, false, "dev", ValueHolding.Held, CategoryRule.Ask, runs: false, deniedAt: null);

        Assert.Equal(ValueStep.Release, plan.Step);
    }

    [Theory]
    [InlineData("staging", ValueStep.OfferReuse)]
    [InlineData("prod", ValueStep.AskValue)]
    [InlineData("production", ValueStep.AskValue)]
    [InlineData("prod-eu", ValueStep.AskValue)]
    public void Another_stage_s_value_is_offered_only_to_a_stage_that_is_not_protected(string stage, ValueStep expected)
    {
        var plan = ValueRequestRules.Plan(ValueRequester.Agent, false, stage, ValueHolding.HeldInOtherStage, CategoryRule.Ask, runs: true, deniedAt: null);

        Assert.Equal(expected, plan.Step);
    }

    [Theory]
    [InlineData(ValueRequester.Agent, false, true, UseOnceOffer.Offered)]
    [InlineData(ValueRequester.Agent, false, false, UseOnceOffer.RunOff)]
    [InlineData(ValueRequester.Agent, true, true, UseOnceOffer.ForField)]
    [InlineData(ValueRequester.Run, false, false, UseOnceOffer.Offered)]
    [InlineData(ValueRequester.Hook, false, false, UseOnceOffer.Offered)]
    public void Use_once_is_offered_only_where_there_is_a_command_for_the_value(ValueRequester requester, bool forField, bool runs, UseOnceOffer expected)
    {
        var plan = ValueRequestRules.Plan(requester, forField, forField ? string.Empty : "dev", ValueHolding.Missing, CategoryRule.Ask, runs, deniedAt: null);

        Assert.Equal((ValueStep.AskValue, expected), (plan.Step, plan.UseOnce));
    }

    [Theory]
    [InlineData("acme", "dev", "STRIPE_KEY", "", "", null)]
    [InlineData("acme", "dev", "STRIPE_KEY", "work/stripe", "", "project")]
    [InlineData("acme", "", "STRIPE_KEY", "", "", "project")]
    [InlineData("acme", "dev", "1BAD", "", "", "variable")]
    [InlineData("", "", "", "work/stripe", "password", null)]
    [InlineData("", "", "", "work/stripe", "KPEX_PASSKEY_KEY", "field")]
    public void The_request_names_a_variable_or_a_field_and_not_both(string project, string stage, string variable, string item, string field, string? argument)
    {
        var problem = ValueRequestRules.Check(new ValueRequest { Project = project, Stage = stage, Variable = variable, Item = item, Field = field, Reason = "deploy", Exposure = ["**"] });

        Assert.Equal(argument, problem?.Argument);
    }

    [Fact]
    public void A_use_once_value_goes_to_one_run_of_its_agent_s_project_stage_then_is_gone()
    {
        var clock = new ManualClock();
        var values = new OneUseValues(clock);
        values.Hold(new OneUseBinding("claude-code", "acme", "dev", "STRIPE_KEY"), "SENTINEL-ONCE", "session-one");

        Assert.Empty(values.TakeFor("codex", "acme", "dev", "session-one"));
        Assert.Empty(values.TakeFor("claude-code", "acme", "staging", "session-one"));

        var taken = values.TakeFor("claude-code", "acme", "dev", "session-one");

        Assert.Equal(("STRIPE_KEY", "SENTINEL-ONCE"), (Assert.Single(taken).Key, taken[0].Value));
        Assert.Empty(values.TakeFor("claude-code", "acme", "dev", "session-one"));
    }

    [Fact]
    public void A_use_once_value_expires_after_its_window()
    {
        var clock = new ManualClock();
        var values = new OneUseValues(clock);
        values.Hold(new OneUseBinding("claude-code", "acme", "dev", "STRIPE_KEY"), "SENTINEL-ONCE", "session-one");

        clock.Advance(ValueRequestRules.OneUseWindow + TimeSpan.FromSeconds(1));

        Assert.Equal(0, values.Count);
        Assert.Empty(values.TakeFor("claude-code", "acme", "dev", "session-one"));
        Assert.Equal(TimeSpan.FromMinutes(2), ValueRequestRules.OneUseWindow);
    }

    [Fact]
    public void A_use_once_value_typed_under_another_unlock_is_dropped_unused()
    {
        var values = new OneUseValues(new ManualClock());
        values.Hold(new OneUseBinding("claude-code", "acme", "dev", "STRIPE_KEY"), "SENTINEL-ONCE", "session-one");

        Assert.Empty(values.TakeFor("claude-code", "acme", "dev", "session-two"));
        Assert.Equal(0, values.Count);
    }

    [Fact]
    public void A_denial_holds_its_name_for_its_unlock_only()
    {
        var denials = new ValueDenials();
        var key = ValueRequestRules.DeniedKey("agent\0claude-code", "acme/dev", "STRIPE_KEY");
        denials.Deny(key, _deniedAt, "session-one");

        Assert.Equal(_deniedAt, denials.DeniedAt(key, "session-one"));
        Assert.Null(denials.DeniedAt(key, "session-two"));
        Assert.Null(denials.DeniedAt(ValueRequestRules.DeniedKey("agent\0claude-code", "acme/dev", "OTHER"), "session-one"));
    }

    [Fact]
    public void A_protected_stage_is_never_offered_another_stage_s_value()
    {
        var prod = ValuePrompt.ForAgent("Claude Code", "claude-code", "acme", "prod", "STRIPE_KEY", string.Empty, "deploy");

        Assert.True(prod.Protected);
        Assert.Throws<ArgumentException>(() => StageReuseOffer.For(prod, "dev", "Stripe"));
    }

    [Theory]
    [InlineData(UseOnceOffer.Offered, ValueAction.UseOnce, "typed", null, ApprovalAnswer.ApprovedOnce)]
    [InlineData(UseOnceOffer.RunOff, ValueAction.UseOnce, "typed", null, ApprovalAnswer.Denied)]
    [InlineData(UseOnceOffer.Offered, ValueAction.UseOnce, null, null, ApprovalAnswer.Denied)]
    [InlineData(UseOnceOffer.Offered, ValueAction.Save, "typed", 0, ApprovalAnswer.ApprovedOnce)]
    [InlineData(UseOnceOffer.Offered, ValueAction.Save, "typed", 5, ApprovalAnswer.Denied)]
    [InlineData(UseOnceOffer.Offered, ValueAction.Link, null, 0, ApprovalAnswer.Denied)]
    [InlineData(UseOnceOffer.Offered, ValueAction.None, "typed", null, ApprovalAnswer.Denied)]
    public async Task The_gate_counts_only_an_answer_the_prompt_offered(UseOnceOffer useOnce, ValueAction action, string? value, int? target, ApprovalAnswer expected)
    {
        var channel = new FakeChannel { Answer = ApprovalAnswer.ApprovedOnce, AnswerValue = _ => (action, value, target) };
        using var gate = new ApprovalGate(channel, new ManualClock(), ApprovalLimits.Default);
        var prompt = ValuePrompt.ForAgent("Claude Code", "claude-code", "acme", "dev", "STRIPE_KEY", string.Empty, "deploy") with
        {
            UseOnce = useOnce,
            SaveTargets = [new ValueSaveTarget(string.Empty, ".env", "env › acme")],
        };

        var said = await gate.AskForValueAsync("value\0agent\0claude-code", prompt, Token);

        Assert.Equal(expected, said.Answer);

        if (expected != ApprovalAnswer.ApprovedOnce)
        {
            Assert.Null(said.Value);
        }
    }

    [Fact]
    public async Task A_denied_value_holds_that_agent_s_next_request_back_a_minute_whatever_it_names()
    {
        var channel = new FakeChannel { Answer = ApprovalAnswer.Denied };
        var clock = new ManualClock();
        using var gate = new ApprovalGate(channel, clock, ApprovalLimits.Default);
        var prompt = ValuePrompt.ForAgent("Claude Code", "claude-code", "acme", "dev", "STRIPE_KEY", string.Empty, "deploy");

        await gate.AskForValueAsync("value\0agent\0claude-code", prompt, Token);
        var again = await gate.AskForValueAsync("value\0agent\0claude-code", prompt with { Variable = "OTHER_KEY" }, Token);
        clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        var later = await gate.AskForValueAsync("value\0agent\0claude-code", prompt with { Variable = "OTHER_KEY" }, Token);

        Assert.Equal(ApprovalAnswer.Cooldown, again.Answer);
        Assert.Equal(ApprovalAnswer.Denied, later.Answer);
        Assert.Equal(2, channel.ValuePrompts.Count);
    }

    [Fact]
    public void A_value_answer_names_its_action_and_never_its_value()
    {
        var answer = new ValueAnswer(ApprovalAnswer.ApprovedOnce, ValueAction.UseOnce, "SENTINEL-ONCE", null);

        Assert.DoesNotContain("SENTINEL", answer.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("SENTINEL", new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "r") { Value = "SENTINEL-ONCE" }.ToString(), StringComparison.Ordinal);
    }
}
