using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The field types this computer knows: what it saw or the person confirmed keeps deciding a request when the vault stores a looser type,
/// until the person confirms that one here.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RecordedTypesTests
{
    private const string _agent = "claude-code";
    private const string _item = "0123456789abcdef0123456789abcdef";

    /// <summary>
    /// A type this computer knows decides beside a looser or other one the vault stores now, as another KeePass app or a synced copy may write:
    /// the stricter answer and the stricter release form are taken apart, so neither type's looser half decides, until the person confirms the new one.
    /// </summary>
    [Theory]
    [InlineData(FieldType.Secret, FieldType.Text, AccessRule.Ask, ReleaseForm.Value)]
    [InlineData(FieldType.PrivateKey, FieldType.Text, AccessRule.Block, ReleaseForm.Value)]
    [InlineData(FieldType.OneTimeCode, FieldType.Certificate, AccessRule.Ask, ReleaseForm.CurrentCode)]
    [InlineData(FieldType.Secret, FieldType.OneTimeCode, AccessRule.Ask, ReleaseForm.CurrentCode)]
    public void A_request_is_decided_by_the_stricter_of_the_known_and_the_stored_type(FieldType known, FieldType stored, AccessRule rule, ReleaseForm release)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-recorded-types-").FullName;

        try
        {
            using ApproverFixture fixture = new();
            using var vault = ClaimedVault.Create(Path.Combine(directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
            EntryName name = new("work", "github");
            vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
            Assert.True(vault.SetFields(name, [new FieldWrite("VALUE", "JBSWY3DPEHPK3PXP", Protect: stored != FieldType.Text, stored)]));
            ApproverHandler handler = new(new VaultCredentialSource(() => vault), new VaultEntryNameLister(() => vault), fixture.Gate, fixture.Rules);
            var rules = TestRules.Open.Saying(FieldType.Text, AccessRule.Allow).Saying(FieldType.Certificate, AccessRule.Allow).Saying(FieldType.OneTimeCode, known == FieldType.Secret ? AccessRule.Allow : null);
            var recorded = rules.Confirming(new ConfirmedType(vault.EntryUuid(name)!, "VALUE", known));

            var held = Decided(recorded);
            Assert.Equal((rule, release, true, stored), (held.Rule, held.Release, held.Unconfirmed, held.Type));
            var confirmed = Decided(recorded.Confirming(new ConfirmedType(vault.EntryUuid(name)!, "VALUE", stored)));
            Assert.Equal((AccessRule.Allow, false), (confirmed.Rule, confirmed.Unconfirmed));

            DecidedRule Decided(AgentRules now)
            {
                fixture.Rules.Rules = now;
                Assert.True(handler.TryAccess(_agent, [], out var access, out _));
                return handler.Decide(access, AskedFor.Read, name, "VALUE");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A type seen stricter than Text is recorded, a looser one later is decided as the recorded one, and a confirmation here replaces it.</summary>
    [Fact]
    public void A_type_seen_once_keeps_its_rule_when_a_looser_one_is_written_later()
    {
        var key = AgentRules.RecordKey(_item, "DEPLOY_KEY");
        var seen = AgentRules.Defaults.Seeing(new Dictionary<string, FieldType>(StringComparer.Ordinal) { [key] = FieldType.PrivateKey, [AgentRules.RecordKey(_item, "REGION")] = FieldType.Text });

        Assert.Equal(FieldType.PrivateKey, seen.ConfirmedFor(_item, "DEPLOY_KEY"));
        Assert.Null(seen.ConfirmedFor(_item, "REGION"));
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
        Assert.Equal(FieldType.Secret, full.ConfirmedFor(_item, "REGION"));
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

    /// <summary>Confirmed types read back from <c>agents.toml</c> as themselves.</summary>
    [Fact]
    public void Confirmed_types_read_back_as_themselves()
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-type-rules-").FullName;

        try
        {
            var file = new AgentRulesFile(Path.Combine(directory, "agents.toml"), Path.Combine(directory, "agents.id"));
            var written = AgentRules.Defaults.Confirming(new ConfirmedType(_item, "API_TOKEN", FieldType.Secret));

            Assert.True(file.TryWrite(written, seal: null, out var problem), problem);
            Assert.True(file.TryRead(out var read, out problem), problem);

            Assert.Equal(written, read);
            Assert.Equal(FieldType.Secret, read.ConfirmedFor(_item.ToUpperInvariant(), "API_TOKEN"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
