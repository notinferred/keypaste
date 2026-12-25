using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ownership;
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

    /// <summary>A reference and a placeholder are the person's to set, so an agent's own is refused unasked and gives no other item's value.</summary>
    [Theory]
    [InlineData("{REF:P@I:<id>}")]
    [InlineData("postgres://u:{REF:P@I:<id>}@db")]
    [InlineData("kp:///work/github?id=<id>#password")]
    [InlineData("kp:///work/github#password")]
    [InlineData("{PASSWORD}")]
    [InlineData(@"\{REF:P@I:<id>\}")]
    [InlineData("{S:\U0001F511}")]
    public async Task A_supplied_value_that_stands_for_another_is_refused_unasked_wherever_it_would_go(string written)
    {
        var value = written.Replace("<id>", _owner.Vault.EntryUuid(new EntryName("work", "github")), StringComparison.Ordinal);
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var variable = await _owner.SaveAsync(new SaveRequest { Project = "acme-api", Environment = "dev", Key = "API_KEY", Reason = "why", Exposure = ["**"], Value = value });
        var password = await _owner.SaveAsync(new SaveRequest { Item = "work/planted", Field = "password", Reason = "why", Exposure = ["**"], Value = value });
        var field = await _owner.SaveAsync(new SaveRequest { Item = "work/planted field", Field = "API_KEY", Reason = "why", Exposure = ["**"], Value = value });

        Assert.DoesNotContain(EnvResolution.Resolve(_owner.Vault, "acme-api", "dev", _owner.Clock).Variables, held => held.Value.Contains("old-password", StringComparison.Ordinal));
        Assert.All([variable, password, field], reply =>
        {
            Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (reply.Decision, reply.Method));
            Assert.Contains("no reference", reply.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain("github", reply.Reason, StringComparison.Ordinal);
        });
        Assert.Empty(_owner.Channel.SuppliedPrompts);
        Assert.Null(_owner.Vault.Find(new EntryName("work", "planted")));
        Assert.Null(_owner.Vault.Find(new EntryName("work", "planted field")));
    }

    /// <summary>A value the vault's format can't hold whole is refused for that alone, whatever it says without the character.</summary>
    [Theory]
    [InlineData("sk-live\uFFFE-1")]
    [InlineData("{RE\u0001F:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}")]
    [InlineData("k\u0001p:///work/github?id=46C9B1FFBD4ABC4BBB260C6190BAD20C#password")]
    public async Task A_supplied_value_or_a_new_title_holding_a_character_the_vault_cant_store_is_refused_unasked(string text)
    {
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var value = await _owner.SaveAsync(Request("work/stripe") with { Value = text });

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (value.Decision, value.Method));
        Assert.Contains("value holds a character keypaste can't store", value.Reason, StringComparison.Ordinal);
        Assert.Equal("the new item's title holds a character keypaste can't store", SaveRequestRules.NameRefusal(new EntryName("work", text)));
        Assert.Empty(_owner.Channel.SuppliedPrompts);
    }

    /// <summary>A text another KeePass app would act on is refused unasked as a value, a new item's title and its folder, saying why.</summary>
    [Theory]
    [InlineData("{CMD:!tool!W=0!}", SaveRequestRules.Acts)]
    [InlineData("key{cmd:!tool!}", SaveRequestRules.Acts)]
    [InlineData("{CLIPBOARD}", SaveRequestRules.Acts)]
    [InlineData("%API_KEY%", SaveRequestRules.FillsFromAround)]
    [InlineData("{GROUP}", SaveRequestRules.FillsFromAround)]
    [InlineData("{NEWPASSWORD}", SaveRequestRules.Acts)]
    public async Task A_supplied_text_another_KeePass_app_would_act_on_is_refused_unasked_wherever_it_would_go(string text, string why)
    {
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        Assert.True(EntryExposure.TryCreate(["**"], out var exposure, out _));

        var variable = await _owner.SaveAsync(new SaveRequest { Project = "acme-api", Environment = "dev", Key = "API_KEY", Reason = "why", Exposure = ["**"], Value = text });
        var field = await _owner.SaveAsync(Request("work/stripe") with { Value = text });
        var title = await _owner.SaveAsync(Request("work/" + text));
        var folder = await _owner.SaveAsync(Request(text + "/stripe") with { Value = null });

        Assert.All([variable, field, title, folder], reply =>
        {
            Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (reply.Decision, reply.Method));
            Assert.Contains(why, reply.Reason, StringComparison.Ordinal);
        });
        Assert.Equal("the new item's title " + why, SessionValues.SurveyField(_owner.Vault, "work/" + text, "STRIPE_KEY", exposure).Refusal);
        Assert.Equal("the new item's folder " + why, SessionValues.SurveyField(_owner.Vault, text + "/stripe", "STRIPE_KEY", exposure).Refusal);
        Assert.Equal(0, _owner.Channel.Asked);
        Assert.Empty(_owner.Channel.SuppliedPrompts);
    }

    [Theory]
    [InlineData("pass \U0001F511 word")]
    [InlineData("p{a}ss}w{rd")]
    [InlineData("{\"type\":\"service_account\",\"key\":{\"id\":\"1\"}}")]
    [InlineData("${HOME}/bin")]
    public async Task A_supplied_secret_that_merely_holds_braces_is_saved(string value)
    {
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await _owner.SaveAsync(Request("work/stripe") with { Value = value });

        Assert.Equal(AuditDecision.Granted, reply.Decision);
        Assert.Equal(value, _owner.Reopened(vault => vault.ReadField(new EntryName("work", "stripe"), "STRIPE_KEY")));
    }

    [Theory]
    [InlineData("{REF:P@T:github}")]
    [InlineData("{PASSWORD}")]
    public async Task A_new_items_title_that_stands_for_another_value_is_refused_unasked(string title)
    {
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;

        var supplied = await _owner.SaveAsync(Request("work/" + title));
        var typed = await _owner.SaveAsync(Request("work/" + title) with { Value = null });
        Assert.True(EntryExposure.TryCreate(["**"], out var exposure, out _));
        var survey = SessionValues.SurveyField(_owner.Vault, "work/" + title, "STRIPE_KEY", exposure);

        Assert.All([supplied, typed], reply => Assert.Equal((AuditMethod.InvalidRequest, SaveRequestRules.NameStandsForAnother), (reply.Method, reply.Reason)));
        Assert.Equal(SaveRequestRules.NameStandsForAnother, survey.Refusal);
        Assert.Equal(0, _owner.Channel.Asked);
        Assert.Empty(_owner.Channel.SuppliedPrompts);
    }

    private static SaveRequest Request(string item) =>
        new() { Item = item, Field = "STRIPE_KEY", Reason = "I created a restricted test key for the seed script.", Exposure = ["**"], Value = _supplied };
}
