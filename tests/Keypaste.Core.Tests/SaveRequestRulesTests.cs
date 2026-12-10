using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The rules for an agent's request to save a value it supplies (THREATS.md T-79): its shape, and that it is put to the person every
/// time, whatever the agent rules allow and whatever the person answered before; an Always allow from a channel saves only this once.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SaveRequestRulesTests : IDisposable
{
    private const string _supplied = "rk_test_SUPPLIED-SENTINEL-4c2e";

    private readonly SuppliedValueOwner _owner = new();

    public void Dispose() => _owner.Dispose();

    [Theory]
    [InlineData("")]
    [InlineData("has\0nul")]
    public void A_supplied_value_that_is_empty_or_holds_a_NUL_is_refused(string value)
    {
        var problem = SaveRequestRules.Check(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "why", Exposure = ["**"], Value = value });

        Assert.Equal("value", problem?.Argument);
    }

    [Fact]
    public void A_supplied_value_longer_than_the_bound_is_refused_and_one_at_the_bound_is_not()
    {
        SaveRequest Of(int length) => new() { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "why", Exposure = ["**"], Value = new string('k', length) };

        Assert.Null(SaveRequestRules.Check(Of(SaveRequestRules.MaximumSuppliedLength)));
        Assert.Equal("value", SaveRequestRules.Check(Of(SaveRequestRules.MaximumSuppliedLength + 1))?.Argument);
    }

    [Fact]
    public async Task A_supplied_value_is_asked_every_time_even_when_every_rule_allows()
    {
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var first = await _owner.SaveAsync(Request("work/stripe"));
        var second = await _owner.SaveAsync(Request("work/stripe-live"));

        Assert.Equal((AuditDecision.Granted, AuditDecision.Granted), (first.Decision, second.Decision));
        Assert.Equal((AuditMethod.Prompt, AuditMethod.Prompt), (first.Method, second.Method));
        Assert.Equal(2, _owner.Channel.SuppliedPrompts.Count);
    }

    [Fact]
    public async Task An_always_allow_a_channel_answers_with_saves_nothing_and_keeps_no_rule()
    {
        _owner.Channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var always = await _owner.SaveAsync(Request("work/stripe"));
        _owner.Clock.Advance(TimeSpan.FromMinutes(2));
        _owner.Channel.Answer = ApprovalAnswer.Denied;
        var next = await _owner.SaveAsync(Request("work/stripe"));

        Assert.Equal(AuditDecision.Denied, always.Decision);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (next.Decision, next.Method));
        Assert.Equal(2, _owner.Channel.SuppliedPrompts.Count);
        Assert.Null(_owner.Reopened(vault => vault.Find(new EntryName("work", "stripe"))));
    }

    [Fact]
    public async Task A_denied_value_is_not_saved_and_the_same_place_is_held_back_without_a_second_prompt()
    {
        _owner.Channel.Answer = ApprovalAnswer.Denied;

        var denied = await _owner.SaveAsync(Request("work/stripe"));
        var again = await _owner.SaveAsync(Request("work/stripe"));

        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (denied.Decision, denied.Method));
        Assert.Equal(AuditMethod.Cooldown, again.Method);
        Assert.Single(_owner.Channel.SuppliedPrompts);
        Assert.Null(_owner.Reopened(vault => vault.Find(new EntryName("work", "stripe"))));
    }

    [Fact]
    public async Task Replacing_a_value_saves_only_once_the_person_confirms_the_replace()
    {
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _owner.Channel.AnswerSupplied = _ => (0, false);

        var unconfirmed = await _owner.SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotated", Exposure = ["**"], Value = _supplied });

        Assert.True(_owner.Channel.SuppliedPrompts[0].Targets[0].Replaces);
        Assert.StartsWith("item changed ", _owner.Channel.SuppliedPrompts[0].Targets[0].Changed, StringComparison.Ordinal);
        Assert.DoesNotContain("old-password", _owner.Channel.SuppliedPrompts[0].Targets[0].ToString(), StringComparison.Ordinal);
        Assert.Equal(AuditDecision.Denied, unconfirmed.Decision);
        Assert.Equal("old-password", _owner.Reopened(vault => vault.Find(new EntryName("work", "github"))!.Password));

        _owner.Channel.AnswerSupplied = _ => (0, true);
        _owner.Clock.Advance(TimeSpan.FromMinutes(2));
        var confirmed = await _owner.SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotated", Exposure = ["**"], Value = _supplied });

        Assert.Equal(AuditDecision.Granted, confirmed.Decision);
        Assert.Equal(_supplied, _owner.Reopened(vault => vault.Find(new EntryName("work", "github"))!.Password));
        Assert.Contains(_owner.Reopened(vault => vault.ReadHistory(new EntryName("work", "github"))!), revision => revision.Fields.Password == "old-password");
    }

    [Fact]
    public async Task The_prompt_shows_the_agent_s_value_and_its_origin_but_no_typed_value_is_asked_for()
    {
        _owner.Channel.Answer = ApprovalAnswer.Denied;

        await _owner.SaveAsync(Request("work/stripe"));

        var shown = Assert.Single(_owner.Channel.SuppliedPrompts);
        Assert.Equal(_supplied, shown.Value.Text);
        Assert.DoesNotContain(_supplied, shown.ToString(), StringComparison.Ordinal);
        Assert.Null(_owner.Channel.LastSavePrompt);
        Assert.Equal("supplied by claude-code; a model has seen it", SuppliedValuePrompt.OriginOf("claude-code"));
    }

    private static SaveRequest Request(string item) =>
        new() { Item = item, Field = "STRIPE_KEY", Reason = "I created a restricted test key for the seed script.", Exposure = ["**"], Value = _supplied };
}
