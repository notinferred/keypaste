using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Rules by type: a rule names a type or every type, an agent or Every agent, and optionally this vault and a project; the most specific
/// rule decides, release forms always apply, a loosening is made only with the person's confirmation in the app, and a type confirmed in
/// this computer's app keeps the stricter rule when the vault stores a looser one.
/// </summary>
[Trait("Level", "Integration")]
public sealed class TypeRulesTests
{
    private const string _agent = "claude-code";
    private const string _item = "0123456789abcdef0123456789abcdef";

    [Fact]
    public void Each_types_default_and_release_form_hold_with_no_rule()
    {
        var rules = AgentRules.Defaults;

        Assert.All([FieldType.Text, FieldType.Url, FieldType.Email, FieldType.Date, FieldType.Checkbox], type => Assert.Equal((AccessRule.Allow, ReleaseForm.Value), Decided(rules, type)));
        Assert.All([FieldType.Secret, FieldType.Note, FieldType.File, FieldType.Certificate], type => Assert.Equal((AccessRule.Ask, ReleaseForm.Value), Decided(rules, type)));
        Assert.Equal((AccessRule.Ask, ReleaseForm.CurrentCode), Decided(rules, FieldType.OneTimeCode));
        Assert.All([FieldType.PrivateKey, FieldType.Passkey], type => Assert.Equal(AccessRule.Block, Decided(rules, type).Rule));
        Assert.Equal(AccessRule.Block, rules.ForTarget(new RuledType(FieldType.OneTimeCode, SetupKey: true)).Rule);
    }

    /// <summary>The most specific rule decides: an agent's over Every agent's, a project's over none, this vault's over every vault's, a type's over every type's.</summary>
    [Fact]
    public void The_most_specific_rule_decides_across_scopes()
    {
        var rules = AgentRules.Defaults
            .Setting(Rule(null, null, null, false), AccessRule.Block, confirmed: true)
            .Setting(Rule(FieldType.Secret, null, null, false), AccessRule.Allow, confirmed: true)
            .Setting(Rule(FieldType.Secret, null, null, true), AccessRule.Ask, confirmed: true)
            .Setting(Rule(null, null, "acme", false), AccessRule.Allow, confirmed: true)
            .Setting(Rule(FieldType.Secret, _agent, null, false), AccessRule.Block, confirmed: true)
            .Setting(Rule(null, _agent, "acme", false), AccessRule.Allow, confirmed: true);

        Assert.Equal(AccessRule.Ask, rules.Decide("cursor", null, "TOKEN", FieldType.Secret, []).Rule);
        Assert.Equal(AccessRule.Block, rules.Decide("cursor", null, "NOTE", FieldType.Note, []).Rule);
        Assert.Equal(AccessRule.Allow, rules.Decide("cursor", null, "NOTE", FieldType.Note, ["acme"]).Rule);
        Assert.Equal(AccessRule.Block, rules.Decide(_agent, null, "TOKEN", FieldType.Secret, []).Rule);
        Assert.Equal(AccessRule.Allow, rules.Decide(_agent, null, "TOKEN", FieldType.Secret, ["acme"]).Rule);
        Assert.Equal(AccessRule.Allow, rules.Decide(null, null, "TOKEN", FieldType.Secret, ["acme"]).Rule);
        Assert.Equal(RuleLevel.Rule, rules.Decide(_agent, null, "TOKEN", FieldType.Secret, ["acme"]).Level);
    }

    /// <summary>An unnamed bridge is decided by rules for Every agent alone, never by an agent's own.</summary>
    [Fact]
    public void An_unnamed_bridge_follows_every_agents_rules()
    {
        var rules = AgentRules.Defaults.Setting(Rule(FieldType.Secret, _agent, null, false), AccessRule.Allow, confirmed: true);

        Assert.Equal(AccessRule.Ask, rules.Decide(null, null, "TOKEN", FieldType.Secret, []).Rule);
        Assert.Equal(AccessRule.Allow, rules.Decide(_agent, null, "TOKEN", FieldType.Secret, []).Rule);
    }

    /// <summary>A rule for every type, and a remembered Allow, never release a setup key, a Private key or a Passkey; only a rule naming one does.</summary>
    [Fact]
    public void Only_a_rule_naming_a_never_released_type_loosens_it()
    {
        var everyType = AgentRules.Defaults.Setting(Rule(null, _agent, null, false), AccessRule.Allow, confirmed: true)
            .Remembering(new RememberedAnswer(_agent, _item, "KEY", AccessRule.Allow), confirmed: true);
        var named = AgentRules.Defaults.Setting(new TypeRule(new RuledType(FieldType.OneTimeCode, SetupKey: true), _agent, false, null, AccessRule.Ask), AccessRule.Allow, confirmed: true);

        Assert.Equal(AccessRule.Block, everyType.Decide(_agent, _item, "KEY", FieldType.PrivateKey, []).Rule);
        Assert.Equal((AccessRule.Allow, ReleaseForm.CurrentCode), Pair(everyType.Decide(_agent, _item, "OTP", FieldType.OneTimeCode, [])));
        Assert.Equal((AccessRule.Allow, ReleaseForm.Value), Pair(named.Decide(_agent, null, "OTP", FieldType.OneTimeCode, [])));
        Assert.True(named.Decide(_agent, null, "OTP", FieldType.OneTimeCode, []).Target.SetupKey);
    }

    /// <summary>A rule that releases unasked, or lets a never-released type leave, holds only once the person confirmed it, and never from a terminal.</summary>
    [Theory]
    [InlineData(FieldType.Secret, AccessRule.Allow)]
    [InlineData(FieldType.Note, AccessRule.Allow)]
    [InlineData(FieldType.PrivateKey, AccessRule.Ask)]
    [InlineData(FieldType.Passkey, AccessRule.Allow)]
    public void A_loosening_needs_the_persons_confirmation(FieldType type, AccessRule rule)
    {
        var scope = Rule(type, _agent, null, false);

        Assert.Same(AgentRules.Defaults, AgentRules.Defaults.Setting(scope, rule, confirmed: false));
        Assert.Throws<ArgumentException>(() => AgentRules.Defaults.Narrowing(scope, rule));
        Assert.NotEmpty(AgentRules.Defaults.AllowConfirmation(scope, rule));
        Assert.Equal(rule, AgentRules.Defaults.Setting(scope, rule, confirmed: true).RuleFor(new RuledType(type), _agent));
    }

    /// <summary>A rule that gives nothing more unasked, a Block or an Ask of an asked type, a terminal makes without asking.</summary>
    [Fact]
    public void A_narrowing_needs_no_confirmation()
    {
        var blocked = AgentRules.Defaults.Narrowing(Rule(FieldType.Text, _agent, null, false), AccessRule.Block);

        Assert.Equal(AccessRule.Block, blocked.Decide(_agent, null, "REGION", FieldType.Text, []).Rule);
        Assert.Empty(AgentRules.Defaults.AllowConfirmation(Rule(FieldType.Secret, null, "acme", false), AccessRule.Block));
    }

    /// <summary>
    /// A type this computer's app confirmed keeps its rule when the vault stores a looser one, as another KeePass app or a synced copy may
    /// write, until the person confirms the new type here.
    /// </summary>
    [Fact]
    public void A_looser_type_written_elsewhere_keeps_the_confirmed_types_rule()
    {
        var rules = AgentRules.Defaults.Confirming(new ConfirmedType(_item, "API_TOKEN", FieldType.Secret));

        var loosened = rules.Decide(_agent, _item, "API_TOKEN", FieldType.Text, []);
        var tightened = rules.Decide(_agent, _item, "API_TOKEN", FieldType.PrivateKey, []);
        var confirmedHere = rules.Confirming(new ConfirmedType(_item, "API_TOKEN", FieldType.Text)).Decide(_agent, _item, "API_TOKEN", FieldType.Text, []);

        Assert.Equal((AccessRule.Ask, true, FieldType.Text), (loosened.Rule, loosened.Unconfirmed, loosened.Type));
        Assert.Equal(AccessRule.Block, tightened.Rule);
        Assert.Equal((AccessRule.Allow, false), (confirmedHere.Rule, confirmedHere.Unconfirmed));
    }

    /// <summary>
    /// A one-time code confirmed here and retyped Secret elsewhere, under a rule allowing one-time codes, is asked and gives only its current
    /// code: the stricter answer and the stricter release form are taken apart, so the setup key never leaves on one Allow.
    /// </summary>
    [Fact]
    public void A_one_time_code_retyped_secret_elsewhere_is_asked_and_gives_only_its_current_code()
    {
        var rules = AgentRules.Defaults
            .Setting(Rule(FieldType.OneTimeCode, null, null, false), AccessRule.Allow, confirmed: true)
            .Confirming(new ConfirmedType(_item, "GITHUB_2FA", FieldType.OneTimeCode));

        var decided = rules.Decide(_agent, _item, "GITHUB_2FA", FieldType.Secret, []);

        Assert.Equal((AccessRule.Ask, ReleaseForm.CurrentCode, true), (decided.Rule, decided.Release, decided.Unconfirmed));
    }

    /// <summary>A Secret confirmed here and retyped One-time code elsewhere, with Secrets allowed, is asked as a one-time code is and gives only its current code.</summary>
    [Fact]
    public void A_secret_retyped_one_time_code_elsewhere_takes_the_stricter_answer_and_form()
    {
        var rules = AgentRules.Defaults
            .Setting(Rule(FieldType.Secret, null, null, false), AccessRule.Allow, confirmed: true)
            .Confirming(new ConfirmedType(_item, "TOKEN", FieldType.Secret));

        var decided = rules.Decide(_agent, _item, "TOKEN", FieldType.OneTimeCode, []);

        Assert.Equal((AccessRule.Ask, ReleaseForm.CurrentCode), (decided.Rule, decided.Release));
    }

    /// <summary>A type seen stricter than Text is recorded, a looser one later is decided as the recorded one, and a confirmation here replaces it.</summary>
    [Fact]
    public void A_type_seen_once_keeps_its_rule_when_a_looser_one_is_written_later()
    {
        var key = AgentRules.RecordKey(_item, "DEPLOY_KEY");
        var seen = AgentRules.Defaults.Seeing(new Dictionary<string, FieldType>(StringComparer.Ordinal) { [key] = FieldType.PrivateKey, [AgentRules.RecordKey(_item, "REGION")] = FieldType.Text });

        Assert.Equal(FieldType.PrivateKey, seen.ConfirmedFor(_item, "DEPLOY_KEY"));
        Assert.Null(seen.ConfirmedFor(_item, "REGION"));
        Assert.Equal(AccessRule.Block, seen.Decide(_agent, _item, "DEPLOY_KEY", FieldType.Text, []).Rule);
        Assert.Equal(FieldType.PrivateKey, seen.Seeing(new Dictionary<string, FieldType>(StringComparer.Ordinal) { [key] = FieldType.Secret }).ConfirmedFor(_item, "DEPLOY_KEY"));
        Assert.Equal(FieldType.Secret, seen.Confirming(new ConfirmedType(_item, "DEPLOY_KEY", FieldType.Secret)).ConfirmedFor(_item, "DEPLOY_KEY"));
    }

    /// <summary>Records that cannot all be kept are never dropped: the rules say so, and every field they do not record counts as at least a Secret.</summary>
    [Fact]
    public void Records_past_the_limit_fail_strict()
    {
        var many = Enumerable.Range(0, AgentRules.MaximumRecords).ToDictionary(index => index.ToString("x16", System.Globalization.CultureInfo.InvariantCulture), _ => FieldType.Secret, StringComparer.Ordinal);
        var full = AgentRules.Defaults.Seeing(many).Confirming(new ConfirmedType(_item, "REGION", FieldType.Text));

        Assert.True(full.RecordsFull);
        Assert.Equal(AgentRules.MaximumRecords, full.Records.Count);
        Assert.Equal(AccessRule.Ask, full.Decide(_agent, _item, "REGION", FieldType.Text, []).Rule);
    }

    /// <summary>On a path no agent rule decides, a field counts as the stricter of its stored type and the one recorded, and it is seen as it goes.</summary>
    [Fact]
    public void The_ledger_decides_by_the_stricter_type_and_sees_each_field()
    {
        var ledger = new TypeLedger();
        ledger.Load(new Dictionary<string, FieldType>(StringComparer.Ordinal) { [AgentRules.RecordKey(_item, "DEPLOY_KEY")] = FieldType.PrivateKey }, full: false);

        Assert.Equal(FieldType.PrivateKey, ledger.Effective(_item, "DEPLOY_KEY", FieldType.Text));
        Assert.Equal(FieldType.OneTimeCode, ledger.Effective(_item, "GITHUB_2FA", FieldType.OneTimeCode));
        Assert.Equal(FieldType.OneTimeCode, ledger.Effective(_item, "GITHUB_2FA", FieldType.Text));
        Assert.Equal(FieldType.Text, ledger.Effective(_item, "REGION", FieldType.Text));
        Assert.Equal([AgentRules.RecordKey(_item, "GITHUB_2FA")], ledger.Seen.Keys);
    }

    /// <summary>A type the person confirms takes the place of one only seen in this unlock, stricter as that may be.</summary>
    [Fact]
    public void A_type_confirmed_in_the_unlock_that_saw_a_stricter_one_holds()
    {
        var ledger = new TypeLedger();
        ledger.Load(new Dictionary<string, FieldType>(StringComparer.Ordinal), full: false);
        Assert.Equal(FieldType.Secret, ledger.Effective(_item, "REGION", FieldType.Secret));

        ledger.Written(AgentRules.Defaults.Seeing(ledger.Seen).Confirming(new ConfirmedType(_item, "REGION", FieldType.Text)).Records, full: false);

        Assert.Equal(FieldType.Text, ledger.Effective(_item, "REGION", FieldType.Text));
        Assert.False(ledger.HoldsNews);
    }

    /// <summary>A type keypaste decides here for a value it wrote replaces the recorded one, and the next sealed change writes it; one written elsewhere still waits.</summary>
    [Fact]
    public void A_type_decided_on_this_computer_replaces_the_recorded_one()
    {
        var recorded = AgentRules.Defaults.Confirming(new ConfirmedType(_item, "PORT", FieldType.Secret)).Confirming(new ConfirmedType(_item, "HOST", FieldType.Secret));
        var ledger = new TypeLedger();
        ledger.Load(recorded.Records, full: false);

        ledger.Redecided(_item, "PORT", FieldType.Text);

        Assert.Equal(FieldType.Text, ledger.Effective(_item, "PORT", FieldType.Text));
        Assert.Equal(FieldType.Secret, ledger.Effective(_item, "HOST", FieldType.Text));
        Assert.True(ledger.HoldsNews);

        var written = recorded.Deciding(ledger.Decided);
        Assert.Equal((FieldType.Text, FieldType.Secret), (written.ConfirmedFor(_item, "PORT"), written.ConfirmedFor(_item, "HOST")));
        ledger.Written(written.Records, full: false);
        Assert.False(ledger.HoldsNews);
        Assert.Equal(FieldType.Text, ledger.Effective(_item, "PORT", FieldType.Text));
    }

    /// <summary>Two fields trading names trade what they are known by, and a name keeps what is stricter of its own.</summary>
    [Fact]
    public void A_record_follows_a_rename_and_never_loosens_the_name_it_goes_to()
    {
        var ledger = new TypeLedger();
        ledger.Load(AgentRules.Defaults.Confirming(new ConfirmedType(_item, "A", FieldType.PrivateKey)).Confirming(new ConfirmedType(_item, "B", FieldType.Secret)).Records, full: false);

        ledger.Renamed(_item, [("A", "B"), ("B", "A")]);

        Assert.Equal(FieldType.PrivateKey, ledger.Effective(_item, "B", FieldType.Text));
        Assert.Equal(FieldType.PrivateKey, ledger.Effective(_item, "A", FieldType.Text));
    }

    /// <summary>With no room for another answer, a block moves to the field's new name, since the old one is gone.</summary>
    [Fact]
    public void A_block_follows_a_rename_when_nothing_more_can_be_remembered()
    {
        var rules = Enumerable.Range(0, AgentRules.MaximumRemembered)
            .Aggregate(AgentRules.Defaults, (held, at) => held.Remembering(new RememberedAnswer(_agent, _item, $"FIELD_{at}", AccessRule.Block), confirmed: true));

        var followed = rules.Following([new FieldRename(_item, "FIELD_0", "ZONE")]);

        Assert.Equal(AgentRules.MaximumRemembered, followed.Answers.Count);
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (followed.Decide(_agent, _item, "ZONE", FieldType.Text, []).Rule, followed.Decide(_agent, _item, "FIELD_0", FieldType.Text, []).Rule));
        Assert.Same(followed, followed.Following([new FieldRename(_item, "FIELD_0", "ZONE")]));
    }

    /// <summary>A field's type comes from its name, its item's kind and what it stores, never looser than any of them says.</summary>
    [Fact]
    public void A_fields_type_is_never_looser_than_its_name_kind_or_protection()
    {
        Assert.Equal(FieldType.Secret, FieldTypes.OfRequest("password", ItemKind.None, null, false));
        Assert.Equal(FieldType.Text, FieldTypes.OfRequest("username", ItemKind.None, null, false));
        Assert.Equal(FieldType.OneTimeCode, FieldTypes.OfRequest("totp", ItemKind.None, null, false));
        Assert.Equal(FieldType.File, FieldTypes.OfRequest("attachment", ItemKind.None, null, false));
        Assert.Equal(FieldType.Secret, FieldTypes.OfRequest("API_TOKEN", ItemKind.None, null, false));
        Assert.Equal(FieldType.Secret, FieldTypes.OfRequest("API_TOKEN", ItemKind.None, FieldType.Text, isProtected: true));
        Assert.Equal(FieldType.OneTimeCode, FieldTypes.OfRequest("otp", ItemKind.None, FieldType.Text, isProtected: false));
        Assert.Equal(FieldType.OneTimeCode, FieldTypes.OfRequest("HmacOtp-Secret", ItemKind.None, null, false));
        Assert.Equal(FieldType.Passkey, FieldTypes.OfRequest("KPEX_PASSKEY_PRIVATE_KEY_PEM", ItemKind.None, FieldType.Secret, false));
        Assert.Equal(FieldType.Secret, FieldTypes.OfRequest(KindFieldNames.Number, ItemKind.Card, FieldType.Text, false));
        Assert.Equal(FieldType.PrivateKey, FieldTypes.OfRequest("DEPLOY", ItemKind.None, FieldType.PrivateKey, true));
    }

    /// <summary>Rules by type, confirmed types and the scopes they name read back from <c>agents.toml</c> as themselves.</summary>
    [Fact]
    public void Rules_by_type_and_confirmed_types_read_back_as_themselves()
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-type-rules-").FullName;

        try
        {
            var file = new AgentRulesFile(Path.Combine(directory, "agents.toml"), Path.Combine(directory, "agents.id"));
            var written = AgentRules.Defaults
                .Setting(Rule(null, _agent, "acme", true), AccessRule.Allow, confirmed: true)
                .Setting(new TypeRule(new RuledType(FieldType.OneTimeCode, SetupKey: true), null, false, null, AccessRule.Ask), AccessRule.Ask, confirmed: true)
                .Setting(Rule(FieldType.Text, null, null, false), AccessRule.Ask, confirmed: true)
                .Confirming(new ConfirmedType(_item, "API_TOKEN", FieldType.Secret));

            Assert.True(file.TryWrite(written, seal: null, out var problem), problem);
            Assert.True(file.TryRead(out var read, out problem), problem);

            Assert.Equal(written, read);
            Assert.Equal(FieldType.Secret, read.ConfirmedFor(_item.ToUpperInvariant(), "API_TOKEN"));
            Assert.Contains("[[rule]]\ntype = \"setup-key\"\nrule = \"ask\"\n", File.ReadAllText(file.Path), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static TypeRule Rule(FieldType? type, string? agent, string? project, bool thisVault) =>
        new(type is { } named ? new RuledType(named) : null, agent, thisVault, project, AccessRule.Ask);

    private static (AccessRule Rule, ReleaseForm Release) Decided(AgentRules rules, FieldType type) => Pair(rules.Decide(_agent, null, "FIELD", type, []));

    private static (AccessRule Rule, ReleaseForm Release) Pair(DecidedRule decided) => (decided.Rule, decided.Release);
}
