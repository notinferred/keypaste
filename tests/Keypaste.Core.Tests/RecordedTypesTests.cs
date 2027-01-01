using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Home;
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

    /// <summary>A stricter type another program saved is known as soon as the file is merged, though nothing has read the item since, so the looser one it saves next decides nothing.</summary>
    [Fact]
    public void A_stricter_type_is_known_from_the_merge_that_brings_it()
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-merged-types-").FullName;

        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            EntryName name = new("work", "github");
            using var vault = ClaimedVault.Create(path, EnvStoreTests.MasterPassword);
            vault.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
            Assert.True(vault.SetFields(name, [new FieldWrite("VALUE", "made up", Protect: false, FieldType.Text)]));
            new EnvStore(vault).Set("shop", "dev", "API_KEY", "made up");
            Projects.ProjectRecords.EnsurePlace(vault, "shop", "dev");
            Projects.ProjectUpkeep.Attach(vault);
            vault.Save();
            vault.Types.Load(new Dictionary<string, FieldType>(StringComparer.Ordinal), full: false);

            using (var other = ClaimedVault.Open(path, EnvStoreTests.MasterPassword))
            {
                Assert.True(other.SetFields(name, [new FieldWrite("VALUE", "made up", Protect: true, FieldType.Secret)]));
                other.Save();
            }

            using var merged = vault.Reload();

            Assert.Equal(FieldType.Secret, merged.Types.Seen[AgentRules.RecordKey(merged.EntryUuid(name)!, "VALUE")]);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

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

    /// <summary>
    /// Another copy marked a field Text that this computer knows as stricter. Replacing its value and undoing that gives back what this
    /// computer knew too, read from its sealed rules as the app reads them, so an agent is asked or refused as before.
    /// </summary>
    [Theory]
    [InlineData(FieldType.Secret, false, false)]
    [InlineData(FieldType.Secret, true, false)]
    [InlineData(FieldType.Secret, true, true)]
    [InlineData(FieldType.PrivateKey, false, false)]
    [InlineData(FieldType.PrivateKey, true, false)]
    [InlineData(FieldType.PrivateKey, true, true)]
    public void Undoing_a_replaced_value_gives_back_the_type_this_computer_knew(FieldType known, bool guessed, bool isWrittenBetween)
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-undo-types-").FullName;

        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            EntryName name = new("work", "github");
            var file = AgentRulesFile.For(directory, VaultIdentity.Of(directory, path));

            using (var first = ClaimedVault.Create(path, EnvStoreTests.MasterPassword))
            {
                first.AddEntry(new VaultEntry { GroupPath = name.GroupPath, Title = name.Title });
                Assert.True(first.SetFields(name, [new FieldWrite("Host", "east", Type: known)]));
                first.Save();
                TestRules.Keep(first, rules => TestRules.Connected(rules).Letting(FieldType.Text));
            }

            using (var other = ClaimedVault.Open(path, EnvStoreTests.MasterPassword))
            {
                other.EditItem(name, new ItemEdit { Fields = [new FieldEdit("Host", "Host", Protect: false, Type: FieldType.Text, TypeGuessed: guessed)] });
                other.Save();
            }

            using var vault = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
            using ApproverFixture fixture = new();
            var held = Rules(file, vault);
            ApproverHandler handler = new(new VaultCredentialSource(() => vault), new VaultEntryNameLister(() => vault), fixture.Gate, held);
            var before = Decided();
            Assert.Equal((known == FieldType.Secret ? AccessRule.Ask : AccessRule.Block, true), (before.Rule, before.Unconfirmed));

            var found = vault.ReadFieldState(name, "Host")!;
            Assert.True(vault.SetFields(name, [new FieldWrite("Host", "true")]));
            var left = vault.ReadFieldState(name, "Host")!;
            Assert.Equal(guessed ? FieldType.Checkbox : FieldType.Text, Assert.Single(vault.Fields(name)!).Type);

            if (isWrittenBetween)
            {
                vault.Save();
                Assert.True(held.TryRecordSeen(out var problem), problem);
                Assert.True(file.TryRead(out var written, out problem), problem);
                Assert.Equal(FieldType.Checkbox, written.ConfirmedFor(vault.EntryUuid(name)!, "Host"));
            }

            Assert.True(vault.PutBackField(name, found, left));

            Assert.Equal("east", vault.ReadField(name, "Host"));
            Assert.Equal(FieldType.Text, Assert.Single(vault.Fields(name)!).Type);
            var after = Decided();
            Assert.Equal((before.Rule, before.Release, before.Unconfirmed), (after.Rule, after.Release, after.Unconfirmed));

            if (isWrittenBetween)
            {
                vault.Save();
                // As a lock does.
                Assert.True(held.TryRecordSeen(out var problem), problem);
                Assert.True(file.TryRead(out var restored, out problem), problem);
                Assert.Equal(known, restored.ConfirmedFor(vault.EntryUuid(name)!, "Host"));
            }

            DecidedRule Decided()
            {
                Assert.True(handler.TryAccess(_agent, [], out var access, out _));
                Assert.Equal(known, access.Rules.ConfirmedFor(vault.EntryUuid(name)!, "Host"));
                return handler.Decide(access, AskedFor.Read, name, "Host");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Undoing_a_cards_brand_leaves_it_text_for_agents_even_when_stored_as_secret()
    {
        var directory = Directory.CreateTempSubdirectory("keypaste-undo-brand-").FullName;

        try
        {
            var path = Path.Combine(directory, "vault.kdbx");
            EntryName name = new(string.Empty, "card");
            using var vault = ClaimedVault.Create(path, EnvStoreTests.MasterPassword);
            vault.CreateEntry(new VaultEntry { Title = name.Title, Kind = ItemKind.Card }, [new FieldWrite(KindFieldNames.Brand, "Visa", Type: FieldType.Secret)], []);
            vault.Save();
            TestRules.Keep(vault, held => TestRules.Connected(held).Letting(FieldType.Text));
            var rules = Rules(AgentRulesFile.For(directory, VaultIdentity.Of(directory, path)), vault);
            using ApproverFixture fixture = new();
            ApproverHandler handler = new(new VaultCredentialSource(() => vault), new VaultEntryNameLister(() => vault), fixture.Gate, rules);

            CheckBrand("Visa");
            var found = vault.ReadFieldState(name, KindFieldNames.Brand)!;
            Assert.True(vault.SetFields(name, [new FieldWrite(KindFieldNames.Brand, "Mastercard")]));
            var left = vault.ReadFieldState(name, KindFieldNames.Brand)!;
            CheckBrand("Mastercard");

            Assert.True(vault.PutBackField(name, found, left));
            CheckBrand("Visa");
            Assert.False(SealedAgentRules.HoldsSeenTypes(vault));

            void CheckBrand(string value)
            {
                Assert.Equal(value, vault.ReadField(name, KindFieldNames.Brand));
                Assert.Equal(FieldType.Secret, Assert.Single(vault.Fields(name)!).Type);
                Assert.True(handler.TryAccess(_agent, [], out var access, out _));
                var decided = handler.Decide(access, AskedFor.Read, name, KindFieldNames.Brand);
                Assert.Equal((FieldType.Text, AccessRule.Allow, ReleaseForm.Value, false), (decided.Type, decided.Rule, decided.Release, decided.Unconfirmed));
                Assert.Null(access.Rules.ConfirmedFor(vault.EntryUuid(name)!, KindFieldNames.Brand));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static SealedAgentRules Rules(AgentRulesFile file, Vault open) => new(file, () => open, new RulesWrite(), edit =>
    {
        if (!edit(open))
        {
            return AgentSave.Unchanged;
        }

        open.Save();
        return AgentSave.Saved;
    });

    /// <summary>What was known is put back over whatever was decided or written since; with nothing known, the vault's own type decides again.</summary>
    [Fact]
    public void What_was_known_of_a_field_is_put_back()
    {
        var ledger = new TypeLedger();
        ledger.Load(AgentRules.Defaults.Confirming(new ConfirmedType(_item, "KEY", FieldType.PrivateKey)).Records, full: false);
        var (key, region) = (ledger.KnownOf(_item, "KEY"), ledger.KnownOf(_item, "REGION"));
        ledger.Redecided(_item, "KEY", FieldType.Text);
        Assert.Equal(FieldType.Secret, ledger.Effective(_item, "REGION", FieldType.Secret));

        ledger.PutBack(_item, "KEY", key, FieldType.Text);
        ledger.PutBack(_item, "REGION", region, FieldType.Text);

        Assert.Equal(FieldType.PrivateKey, ledger.Effective(_item, "KEY", FieldType.Text));
        Assert.Equal(FieldType.Text, ledger.Effective(_item, "REGION", FieldType.Text));
        Assert.False(ledger.HoldsNews);
    }

    /// <summary>A change made before the rules were read is undone the same: what they record then holds.</summary>
    [Fact]
    public void What_was_known_before_the_records_were_read_is_never_looser_than_they_say()
    {
        var ledger = new TypeLedger();
        var known = ledger.KnownOf(_item, "KEY");
        ledger.Redecided(_item, "KEY", FieldType.Text);
        ledger.PutBack(_item, "KEY", known, FieldType.Text);

        ledger.Load(AgentRules.Defaults.Confirming(new ConfirmedType(_item, "KEY", FieldType.PrivateKey)).Records, full: false);

        Assert.Equal(FieldType.PrivateKey, ledger.Effective(_item, "KEY", FieldType.Text));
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
