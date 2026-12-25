using KeePassLib;
using KeePassLib.Security;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Every value of a project is hidden and protected in the file, however it got there, until a person marks its key "not secret".</summary>
[Trait("Level", "Integration")]
public sealed class NotSecretKeyTests : IDisposable
{
    private const string _project = "shop";
    private const string _master = EnvStoreTests.MasterPassword;
    private const string _privateKey = "-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----";

    private static readonly EntryName _login = new("work", "Acme");
    private static readonly DateTime _later = new(2036, 7, 26, 14, 0, 0, DateTimeKind.Utc);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-not-secret-").FullName;
    private readonly ValueMarks _marks = new();

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _marks.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>The most ordinary names and values there are, and a type a command names, written every way keypaste has.</summary>
    [Theory]
    [InlineData("set")]
    [InlineData("set again")]
    [InlineData("import")]
    [InlineData("table")]
    [InlineData("link")]
    [InlineData("item page")]
    [InlineData("tagged login")]
    [InlineData("untagged and back")]
    [InlineData("note")]
    [InlineData("history")]
    [InlineData("trash")]
    [InlineData("another app")]
    public void A_value_is_saved_protected_and_hidden_however_it_is_written(string way)
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            Write(vault, way);
            vault.Save();
        }

        if (way == "another app")
        {
            ForeignEdit.Apply(VaultPath, _master, "PORT", _later, entry => entry.Strings.Set("PORT", new ProtectedString(false, "3001")));
            using var opened = ClaimedVault.Open(VaultPath, _master);
            AssertHidden(opened);
            opened.AddEntry(new VaultEntry { Title = "other" });
            opened.Save();
        }

        // A key that was ever marked keeps its earlier versions as they were written.
        Assert.Empty(UnprotectedIn(VaultPath, earlier: way != "untagged and back"));
        using var saved = ClaimedVault.Open(VaultPath, _master);
        AssertHidden(saved);
    }

    [Fact]
    public void The_update_leaves_every_value_of_a_project_protected_and_hidden()
    {
        var path = UpgradeFixture.Copy(_directory);
        ForeignEdit.InFile(path, UpgradeFixture.Password, database =>
        {
            foreach (var home in database.RootGroup.GetEntries(true).Where(entry => entry.Strings.ReadSafe(PwDefs.TitleField) == UpgradeFixture.Home.Title))
            {
                home.Strings.Set("PORT", new ProtectedString(false, "2999"));
                home.CreateBackup(database);
                home.Strings.Set("PORT", new ProtectedString(false, "3000"));
            }
        });

        using (var vault = ClaimedVault.Open(path, UpgradeFixture.Password))
        {
            Assert.NotNull(VaultUpgrade.Run(vault));
            AssertHidden(vault);
        }

        Assert.Empty(UnprotectedIn(path, UpgradeFixture.Password));
        using var upgraded = ClaimedVault.Open(path, UpgradeFixture.Password);
        Assert.Contains(Table(upgraded).Keys, key => key.Name == "PORT");
        AssertHidden(upgraded);
    }

    [Fact]
    public void A_mark_shows_the_key_in_every_environment_and_nothing_else_and_goes_again()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            Apply(vault, Set("PORT", "dev", "3000"), Set("PORT", "prod", "80"), Set("HOST", "dev", "localhost"));
            NotSecretKeys.Mark(vault, _project, "PORT");
            vault.Save();
        }

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal(["3000", "80"], Shown(vault, "PORT"));
            Assert.Empty(Shown(vault, "HOST"));
            Assert.Equal(["HOST"], UnmarkedKeys(vault));

            // A value written since keeps the mark, in an environment that had none too.
            Apply(vault, Set("PORT", "prod", "443"), Set("PORT", "staging", "8080"));
            new EnvStore(vault).Set(_project, "dev", "PORT", "3001");
            vault.Save();
        }

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal(["3001", "443", "8080"], Shown(vault, "PORT"));
            NotSecretKeys.MakeSecret(vault, _project, "PORT");
            Assert.Empty(Shown(vault, "PORT"));
            vault.Save();
        }

        Assert.Empty(UnprotectedIn(VaultPath, earlier: false));
        using var last = ClaimedVault.Open(VaultPath, _master);
        Assert.False(NotSecretKeys.Has(last, _project, "PORT"));
        AssertHidden(last);
    }

    /// <summary>The mark answers a question and never undoes a Never: what the person set for the agent is asked first.</summary>
    [Theory]
    [InlineData(null, AccessRule.Allow)]
    [InlineData(AccessRule.Allow, AccessRule.Allow)]
    [InlineData(AccessRule.Ask, AccessRule.Allow)]
    [InlineData(AccessRule.Block, AccessRule.Block)]
    public void A_mark_answers_what_an_agent_would_be_asked_and_never_a_Never(AccessRule? set, AccessRule marked)
    {
        using var fixture = new ApproverFixture();
        using var vault = ClaimedVault.Create(VaultPath, _master);
        Apply(vault, Set("PORT", "dev", "3000"), Set("HOST", "dev", "localhost"));
        NotSecretKeys.Mark(vault, _project, "PORT");
        var handler = new ApproverHandler(new VaultCredentialSource(() => vault), new VaultEntryNameLister(() => vault), fixture.Gate, fixture.Rules);
        var rules = set is { } rule ? AgentRules.Defaults.Setting(new TypeRule(null, "claude-code", false, null, rule), rule, confirmed: true) : AgentRules.Defaults;

        Assert.Equal(marked, handler.DecideVariable(rules, "claude-code", EnvStore.VariableItem(_project, "PORT"), "PORT").Rule);
        Assert.Equal(set ?? AccessRule.Ask, handler.DecideVariable(rules, "claude-code", EnvStore.VariableItem(_project, "HOST"), "HOST").Rule);
        Assert.Equal(marked, handler.Decide(rules, "claude-code", EnvStore.VariableItem(_project, "PORT"), RequestSubject.OfField("PORT")).Rule);

        // A rule for one type the value isn't leaves the mark's answer.
        var secrets = AgentRules.Defaults.Setting(new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, null, AccessRule.Block), AccessRule.Block, confirmed: true);
        Assert.Equal(AccessRule.Allow, handler.DecideVariable(secrets, "claude-code", EnvStore.VariableItem(_project, "PORT"), "PORT").Rule);
    }

    [Fact]
    public void Agents_are_asked_about_a_hidden_value_and_given_a_marked_one_by_its_type()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        Apply(vault, Set("PORT", "dev", "3000"), Set("SUPPORT_EMAIL", "dev", "help@example.com"), Set("DEBUG", "dev", "true"));

        Assert.All(["PORT", "SUPPORT_EMAIL", "DEBUG"], key => Assert.Equal(AccessRule.Ask, Decided(key)));
        NotSecretKeys.Mark(vault, _project, "PORT");

        // Until the app records the person's choice on this computer, the type it first saw decides.
        Assert.Equal(AccessRule.Ask, Decided("PORT"));
        var shown = Assert.Single(NotSecretKeys.Shown(vault, _project, new HashSet<string>(StringComparer.Ordinal) { "PORT" }));
        vault.Types.Written(AgentRules.Defaults.Seeing(vault.Types.Seen).Confirming(new ConfirmedType(shown.Item.Uuid!, shown.Field, shown.Type)).Records, full: false);
        Assert.Equal(AccessRule.Allow, Decided("PORT"));
        Assert.Equal(AccessRule.Ask, Decided("SUPPORT_EMAIL"));

        AccessRule Decided(string key) => AgentRules.Defaults.Decide("claude-code", null, key, vault.TypeOfCustom(EnvStore.VariableItem(_project, key), key), []).Rule;
    }

    /// <summary>An address built from a hidden value is decided as that value is, though its own key is marked or its type is one agents get.</summary>
    [Theory]
    [InlineData(null, AccessRule.Ask)]
    [InlineData(AccessRule.Block, AccessRule.Block)]
    public void An_address_built_from_a_hidden_value_is_decided_as_that_value_is(AccessRule? secrets, AccessRule given)
    {
        using var fixture = new ApproverFixture();
        using var vault = ClaimedVault.Create(VaultPath, _master);
        AddLogin(vault);
        vault.SetFields(_login, [new FieldWrite("API_TOKEN", "made-up", Protect: true), new FieldWrite("Link", "x/{S:API_TOKEN}", Protect: false, FieldType.Text), new FieldWrite("Mail", "x/{USERNAME}", Protect: false, FieldType.Text)]);
        Apply(vault, Set("PORT", "dev", "3000"), Set("HOST", "dev", "x"));
        NotSecretKeys.Mark(vault, _project, "HOST");
        NotSecretKeys.Mark(vault, _project, "PORT");
        var host = EnvStore.VariableItem(_project, "HOST");
        vault.EditItem(host, new ItemEdit { Password = "made-up" });
        vault.SetFields(host, [new FieldWrite("HOST", "x/{PASSWORD}")]);
        var handler = new ApproverHandler(new VaultCredentialSource(() => vault), new VaultEntryNameLister(() => vault), fixture.Gate, fixture.Rules);
        var rules = secrets is { } rule ? AgentRules.Defaults.Setting(new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, null, rule), rule, confirmed: true) : AgentRules.Defaults;

        Assert.Equal(given, handler.DecideVariable(rules, "claude-code", host, "HOST").Rule);
        Assert.Equal(given, handler.Decide(rules, "claude-code", _login, RequestSubject.OfField("Link")).Rule);
        Assert.Equal(AccessRule.Allow, handler.Decide(rules, "claude-code", _login, RequestSubject.OfField("Mail")).Rule);
        Assert.Equal(AccessRule.Allow, handler.DecideVariable(rules, "claude-code", EnvStore.VariableItem(_project, "PORT"), "PORT").Rule);

        vault.EditItem(_login, new ItemEdit { Url = "https://acme.test/{S:API_TOKEN}" });
        Assert.Equal(given, handler.Decide(rules, "claude-code", _login, "url").Rule);
    }

    /// <summary>A mark synced from another computer doesn't open what this one knew as a secret until the person confirms it here; a key new here counts at once.</summary>
    [Theory]
    [InlineData(true, AccessRule.Ask)]
    [InlineData(false, AccessRule.Allow)]
    public void A_mark_from_another_computer_waits_only_for_a_key_this_one_knew_as_a_secret(bool wasKnown, AccessRule given)
    {
        var known = AgentRules.Defaults;

        using (var here = ClaimedVault.Create(VaultPath, _master))
        {
            Apply(here, Set(wasKnown ? "PORT" : "HOST", "dev", "3000"));
            here.SeeEveryType();
            known = known.Seeing(here.Types.Seen);
            here.Save();
        }

        using (var elsewhere = ClaimedVault.Open(VaultPath, _master))
        {
            Apply(elsewhere, Set("PORT", "dev", "3000"));
            NotSecretKeys.Mark(elsewhere, _project, "PORT");
            elsewhere.Save();
        }

        using var synced = ClaimedVault.Open(VaultPath, _master);
        synced.Types.Load(known.Records, full: false);
        synced.SeeEveryType();
        Assert.Equal(["3000"], Shown(synced, "PORT"));

        using var fixture = new ApproverFixture();
        var handler = new ApproverHandler(new VaultCredentialSource(() => synced), new VaultEntryNameLister(() => synced), fixture.Gate, fixture.Rules);
        Assert.Equal(given, handler.DecideVariable(known.Seeing(synced.Types.Seen), "claude-code", EnvStore.VariableItem(_project, "PORT"), "PORT").Rule);
    }

    /// <summary>
    /// Under each rule that asks, a key marked elsewhere counts at once when it is new here, and otherwise from when the person has agents here
    /// get it, in an environment added elsewhere too.
    /// </summary>
    [Theory]
    [InlineData(FieldType.Text, null, "PORT", "3000")]
    [InlineData(null, null, "PORT", "3000")]
    [InlineData(null, "claude-code", "PORT", "3000")]
    [InlineData(FieldType.Url, null, "SITE", "https://acme.test")]
    public void A_key_marked_elsewhere_counts_the_same_under_every_rule_that_asks(FieldType? type, string? agent, string key, string value)
    {
        var asks = AgentRules.Defaults.Setting(new TypeRule(type is { } named ? new RuledType(named) : null, agent, false, null, AccessRule.Ask), AccessRule.Ask, confirmed: true);
        var known = asks;

        using (var here = ClaimedVault.Create(VaultPath, _master))
        {
            Apply(here, Set(key, "dev", value));
            here.SeeEveryType();
            known = known.Seeing(here.Types.Seen);
            here.Save();
        }

        using (var elsewhere = ClaimedVault.Open(VaultPath, _master))
        {
            NotSecretKeys.Mark(elsewhere, _project, key);
            Apply(elsewhere, Set(key, "prod", value));
            elsewhere.Save();
        }

        using var synced = ClaimedVault.Open(VaultPath, _master);
        var shown = NotSecretKeys.Shown(synced, _project, new HashSet<string>(StringComparer.Ordinal) { key });
        Assert.Equal(2, shown.Count);

        using var fixture = new ApproverFixture();
        var handler = new ApproverHandler(new VaultCredentialSource(() => synced), new VaultEntryNameLister(() => synced), fixture.Gate, fixture.Rules);

        IEnumerable<AccessRule> Given(AgentRules rules) => shown.SelectMany(held => new[]
        {
            handler.Decide(rules, "claude-code", held.Item, key).Rule,
            handler.DecideVariable(rules, "claude-code", held.Item, key).Rule,
        }).Distinct();

        var confirmed = shown.Aggregate(known, (rules, held) => rules.Confirming(new ConfirmedType(held.Item.Uuid!, key, held.Type)));

        Assert.Equal([AccessRule.Ask], Given(known));
        Assert.Equal([AccessRule.Allow], Given(confirmed));
        Assert.Equal([AccessRule.Allow], Given(asks));
    }

    /// <summary>A mark is on the key, so one environment holding a kind that never shows stays hidden while the others show.</summary>
    [Theory]
    [InlineData(_privateKey)]
    [InlineData("otpauth://totp/Shop:sam?secret=JBSWY3DPEHPK3PXP&issuer=Shop")]
    [InlineData("link")]
    public void A_private_key_a_one_time_code_and_a_link_stay_hidden_under_a_marked_key(string value)
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            AddLogin(vault);
            Apply(vault, Set("PORT", "dev", "3000"), value == "link" ? Use(vault, "PORT", "prod") : Set("PORT", "prod", value));
            NotSecretKeys.Mark(vault, _project, "PORT");
            Assert.Equal(["3000"], Shown(vault, "PORT"));

            // The same value given after the mark.
            Apply(vault, value == "link" ? Use(vault, "PORT", "staging") : Set("PORT", "staging", value));
            vault.Save();
        }

        using var saved = ClaimedVault.Open(VaultPath, _master);
        Assert.Equal(["3000"], Shown(saved, "PORT"));
        Assert.All(Table(saved).Keys.Single(key => key.Name == "PORT").Cells.Where(cell => cell.Environment != "dev"), cell => Assert.True(cell.HasValue && cell.IsHidden));
    }

    [Fact]
    public void A_private_key_another_app_leaves_unprotected_under_a_marked_key_is_hidden()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            Apply(vault, Set("PORT", "dev", "3000"));
            NotSecretKeys.Mark(vault, _project, "PORT");
            vault.Save();
        }

        ForeignEdit.Apply(VaultPath, _master, "PORT", _later, entry => entry.Strings.Set("PORT", new ProtectedString(false, _privateKey)));

        using var opened = ClaimedVault.Open(VaultPath, _master);
        Assert.Empty(Shown(opened, "PORT"));
    }

    [Fact]
    public void A_value_another_app_protected_is_hidden_though_its_key_is_marked()
    {
        using (var vault = ClaimedVault.Create(VaultPath, _master))
        {
            Apply(vault, Set("PORT", "dev", "3000"));
            NotSecretKeys.Mark(vault, _project, "PORT");
            vault.Save();
        }

        ForeignEdit.Apply(VaultPath, _master, "PORT", _later, entry => entry.Strings.Set("PORT", new ProtectedString(true, "3000")));

        using var opened = ClaimedVault.Open(VaultPath, _master);
        AssertHidden(opened);
    }

    [Fact]
    public void A_rename_of_the_whole_key_takes_its_mark_along_and_leaves_none_behind()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        Apply(vault, Set("PORT", "dev", "3000"));
        NotSecretKeys.Mark(vault, _project, "PORT");

        Rename(vault, "PORT", "dev", "WEB_PORT");

        Assert.Equal(["3000"], Shown(vault, "WEB_PORT"));
        Apply(vault, Set("PORT", "dev", "hunter2"));
        Assert.Empty(Shown(vault, "PORT"));
    }

    [Fact]
    public void A_rename_in_one_environment_is_hidden_under_its_new_name_and_the_rest_keep_showing()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        Apply(vault, Set("PORT", "dev", "3000"), Set("PORT", "prod", "80"));
        NotSecretKeys.Mark(vault, _project, "PORT");

        Rename(vault, "PORT", "dev", "WEB_PORT");

        Assert.Empty(Shown(vault, "WEB_PORT"));
        Assert.Equal(["80"], Shown(vault, "PORT"));
        vault.Save();
        Assert.DoesNotContain("WEB_PORT", UnprotectedIn(VaultPath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_secret_renamed_to_a_marked_name_or_one_whose_mark_was_taken_off_is_hidden(bool isMarked)
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        Apply(vault, Set("PORT", "dev", "3000"), Set("OTHER", "prod", "made-up"));
        NotSecretKeys.Mark(vault, _project, "PORT");

        if (!isMarked)
        {
            NotSecretKeys.MakeSecret(vault, _project, "PORT");
            Apply(vault, new ProjectTableChange(ProjectTableChangeKind.RemoveKey, "PORT"));
            NotSecretKeys.Mark(vault, _project, "OTHER");
        }

        Rename(vault, "OTHER", "prod", "PORT");

        Assert.DoesNotContain("made-up", Shown(vault, "PORT"));
    }

    [Fact]
    public void An_item_in_two_projects_shows_only_when_both_mark_its_key()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        Apply(vault, Set("PORT", "dev", "3000"));
        Assert.True(ProjectTag.TryFor("other", "dev", out var tag, out _));
        vault.AddTag(EnvStore.VariableItem(_project, "PORT"), tag);

        NotSecretKeys.Mark(vault, _project, "PORT");

        Assert.Empty(Shown(vault, "PORT"));
    }

    [Fact]
    public void Removing_a_key_takes_its_mark_off()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        Apply(vault, Set("PORT", "dev", "3000"));
        NotSecretKeys.Mark(vault, _project, "PORT");

        Apply(vault, new ProjectTableChange(ProjectTableChangeKind.RemoveKey, "PORT"));
        Apply(vault, Set("PORT", "dev", "made-up"));

        Assert.Empty(Shown(vault, "PORT"));
    }

    private static void AddLogin(Vault vault)
    {
        vault.CreateGroup(string.Empty, _login.GroupPath, out _);
        vault.CreateEntry(new VaultEntry { GroupPath = _login.GroupPath, Title = _login.Title }, [new FieldWrite("PORT", "3000", Protect: false, Type: FieldType.Text)], []);
    }

    private static void Write(Vault vault, string way)
    {
        var store = new EnvStore(vault);

        switch (way)
        {
            case "set":
                Assert.True(store.Set(_project, "dev", "PORT", "3000", type: FieldType.Text).WritesAnything);
                break;
            case "set again":
            case "another app":
                store.Set(_project, "dev", "PORT", "3000");
                store.Set(_project, "dev", "PORT", "3001", type: FieldType.Text);
                break;
            case "import":
                var plan = store.Plan(_project, "dev", [new("PORT", "3000"), new("NODE_ENV", "production"), new("SUPPORT_EMAIL", "help@example.com")]);
                Assert.True(store.TryApply(plan, out var rejection), rejection);
                break;
            case "table":
                Apply(vault, Set("PORT", "dev", "3000"), Set("DEBUG", "prod", "true"));
                break;
            case "note":
                Assert.True(store.Set(_project, "dev", "PORT", "one\ntwo", type: FieldType.Note).WritesAnything);
                vault.EditItem(EnvStore.VariableItem(_project, "PORT"), new ItemEdit { Fields = [new FieldEdit("PORT", "PORT", Protect: false, Type: FieldType.Note, ShowsNote: true)] });
                break;
            case "link":
                AddLogin(vault);
                Apply(vault, Use(vault, "PORT", "dev"));
                break;
            case "item page":
                store.Set(_project, "dev", "PORT", "3000");
                vault.EditItem(EnvStore.VariableItem(_project, "PORT"), new ItemEdit { Fields = [new FieldEdit("PORT", "PORT", "3001", Protect: false, FieldType.Text), new FieldEdit(null, "DEBUG", "true", Protect: false, FieldType.Checkbox)] });
                break;
            case "tagged login":
                AddLogin(vault);
                Assert.True(ProjectTag.TryFor(_project, "dev", out var tag, out _));
                vault.AddTag(_login, tag);
                break;
            case "history":
                store.Set(_project, "dev", "PORT", "3000");
                store.Set(_project, "dev", "PORT", "3001");
                Assert.True(vault.RestoreRevision(EnvStore.VariableItem(_project, "PORT"), 0));
                break;
            case "trash":
                store.Set(_project, "dev", "PORT", "3000");
                store.Set(_project, "dev", "HOST", "localhost");
                store.Remove(_project, "dev", "PORT");
                break;
            case "untagged and back":
                Apply(vault, Set("PORT", "dev", "3000"));
                NotSecretKeys.Mark(vault, _project, "PORT");
                NotSecretKeys.MakeSecret(vault, _project, "PORT");
                break;
            default:
                throw new InvalidOperationException(way);
        }
    }

    private void Rename(Vault vault, string from, string environment, string to)
    {
        var item = Table(vault).Keys.Single(key => key.Name == from).Cells.Single(cell => cell.Environment == environment).Source!.HeldBy;
        Assert.Equal(ItemEditOutcome.Edited, vault.EditItem(item, new ItemEdit { Fields = [new FieldEdit(from, to)] }).Outcome);
    }

    private static ProjectTableChange Set(string key, string environment, string value) => new(ProjectTableChangeKind.SetValue, key, environment, value);

    private static ProjectTableChange Use(Vault vault, string key, string environment) =>
        new(ProjectTableChangeKind.UseLogin, key, environment, Login: new ProjectLogin(_login with { Uuid = vault.EntryUuid(_login) }, "PORT"));

    private static void Apply(Vault vault, params ProjectTableChange[] changes) => ProjectTableEdit.Apply(vault, _project, changes);

    private ProjectTable Table(Vault vault) => ProjectTable.Read(vault, _project, _marks, TimeProvider.System);

    private IReadOnlyList<string> Shown(Vault vault, string key) =>
        [.. Table(vault).Keys.Where(each => each.Name == key).SelectMany(each => each.Cells).Select(cell => cell.Plain).OfType<string>().Order(StringComparer.Ordinal)];

    private IEnumerable<string> UnmarkedKeys(Vault vault) => Table(vault).Keys.Where(key => !key.IsNotSecret).Select(key => key.Name);

    private void AssertHidden(Vault vault)
    {
        var table = Table(vault);
        Assert.NotEmpty(table.Keys);
        Assert.All(table.Keys.SelectMany(key => key.Cells), cell => Assert.Null(cell.Plain));

        foreach (var entry in vault.ReadEnvSnapshot().Entries.Where(entry => entry.IsTaggedInto(_project)))
        {
            var fields = vault.Fields(entry.Name with { Uuid = entry.Uuid })!;
            Assert.All(entry.VariableFields(_project), variable =>
            {
                var field = fields.Single(field => field.Name == variable.Key);
                Assert.True(field.IsProtected && !FieldTypes.ShowsValue(field, ItemKind.None), variable.Key);
            });
        }
    }

    /// <summary>The variables of the project the file holds without protection, on every item tagged into it and, when asked, in its earlier versions.</summary>
    private static List<string> UnprotectedIn(string path, string master = _master, bool earlier = true) => ForeignEdit.Read(path, master, database =>
        database.RootGroup.GetEntries(true)
            .Where(entry => entry.Tags.Any(tag => tag.StartsWith($"env:{_project}", StringComparison.Ordinal)))
            .SelectMany(entry => earlier ? new[] { entry }.Concat(entry.History) : [entry])
            .SelectMany(entry => entry.Strings.Where(field => !PwDefs.IsStandardField(field.Key) && !field.Value.IsProtected))
            .Select(field => field.Key)
            .ToList());
}
