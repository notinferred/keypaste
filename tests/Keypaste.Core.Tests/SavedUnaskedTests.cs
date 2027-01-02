using KeePassLib;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Editing;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What an agent may save without asking is a value that isn't there yet; whether one is, the vault says, never the agent.</summary>
[Trait("Level", "Integration")]
public sealed class SavedUnaskedTests : IDisposable
{
    private const string _sent = "sk_test_made_up_sent";

    private const string _held = "sk_test_made_up_held";

    private readonly SuppliedValueOwner _owner = new();

    public SavedUnaskedTests() => _owner.Rules.Rules = TestRules.Open.Saying(AccessActions.Save, AccessRule.Allow, agent: "claude-code");

    public void Dispose() => _owner.Dispose();

    [Fact]
    public async Task A_new_key_is_saved_without_asking_and_its_line_names_the_setting()
    {
        var reply = await _owner.SaveAsync(Sent());

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (reply.Decision, reply.Method));
        Assert.Empty(_owner.Channel.Questions);
        Assert.Equal(_sent, Kept());
        Assert.Contains("set Save keys it was given to Without asking for this agent", reply.Reason, StringComparison.Ordinal);
        Assert.Contains(_owner.Rules.Rules.Sentences.Access[^1].Id, _owner.Log.Text(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ApprovalAnswer.Denied, _held)]
    [InlineData(ApprovalAnswer.ApprovedOnce, _sent)]
    public async Task A_key_that_is_there_is_asked_about_though_the_agent_names_no_item(ApprovalAnswer answer, string kept)
    {
        Hold();
        _owner.Channel.Answer = answer;

        await _owner.SaveAsync(Sent());

        Assert.Equal((AskedFor.Save, true), (Assert.Single(_owner.Channel.Questions).Ask.For, _owner.Channel.LastAsk!.KeyHasValue));
        Assert.Equal(kept, Kept());
    }

    [Fact]
    public async Task A_key_that_appears_before_the_write_is_asked_about_and_not_replaced()
    {
        _owner.BeforeWrite = Hold;

        var reply = await _owner.SaveAsync(Sent());

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal((AskedFor.Save, true), (Assert.Single(_owner.Channel.Questions).Ask.For, _owner.Channel.LastAsk!.KeyHasValue));
        Assert.Equal(_held, Kept());
    }

    [Fact]
    public async Task An_agent_without_a_name_is_asked_about_a_key_all_agents_save_without_asking()
    {
        _owner.Rules.Rules = TestRules.Open.Saying(AccessActions.Save, AccessRule.Allow);
        _owner.Channel.Answer = ApprovalAnswer.Denied;

        var reply = await _owner.SaveAsync(Sent(), label: null);

        Assert.Equal((AuditDecision.Denied, NothingGiven.Reason), (reply.Decision, reply.Reason));
        Assert.Equal("prompt", _owner.Log.Lines()[^1].GetProperty("method").GetString());
        Assert.Single(_owner.Channel.Questions);
        Assert.Null(Kept());
    }

    [Fact]
    public async Task A_key_the_person_never_lets_it_save_is_refused_unasked()
    {
        _owner.Rules.Rules = TestRules.Open.Saying(AccessActions.Save, AccessRule.Block);

        var reply = await _owner.SaveAsync(Sent());

        Assert.Equal(NothingGiven.Method, reply.Method);
        Assert.Contains("set Save keys it was given to Never for all agents", _owner.Log.LastReason, StringComparison.Ordinal);
        Assert.Empty(_owner.Channel.Questions);
    }

    [Fact]
    public async Task A_never_for_saving_also_refuses_a_save_over_a_key_that_is_there()
    {
        Hold();
        _owner.Rules.Rules = TestRules.Open.Saying(AccessActions.Save, AccessRule.Block).Saying(AccessActions.Replace, AccessRule.Allow);

        var reply = await _owner.SaveAsync(Sent());

        Assert.Equal(NothingGiven.Method, reply.Method);
        Assert.Empty(_owner.Channel.Questions);
        Assert.Equal(_held, Kept());
    }

    /// <summary>What is said of a folder holds for an item that is to be made in it, a new folder within it included.</summary>
    [Theory]
    [InlineData("work/new", AccessRule.Block, AuditMethod.Blocked)]
    [InlineData("work/deeper/new", AccessRule.Block, AuditMethod.Blocked)]
    [InlineData("work/new", AccessRule.Ask, AuditMethod.Prompt)]
    [InlineData("home/new", AccessRule.Block, AuditMethod.Allowed)]
    public async Task What_is_said_of_a_folder_holds_for_a_new_item_in_it(string item, AccessRule said, AuditMethod expected)
    {
        var folder = VaultContents.Read(_owner.Vault).Folders.Single(held => held.Name == "work");
        _owner.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _owner.Rules.Rules = _owner.Rules.Rules.SayingIn(_owner.Vault, AccessActions.Save, said, new AccessPlace { Folder = folder.Id, FolderName = folder.Name }, agent: "claude-code");

        var reply = await _owner.SaveAsync(new SaveRequest { Item = item, Field = "API_TOKEN", Reason = "a new key", Exposure = ["**"], Value = _sent });

        Assert.Equal(expected == AuditMethod.Blocked ? NothingGiven.Method : expected, reply.Method);
    }

    /// <summary>Two folders beside each other can have one name: a new item goes into the first, so what is said of that one decides.</summary>
    [Theory]
    [InlineData(true, AuditMethod.Blocked)]
    [InlineData(false, AuditMethod.Allowed)]
    public async Task Of_two_folders_with_one_name_the_one_a_new_item_goes_into_decides(bool saidOfFirst, AuditMethod expected)
    {
        using SuppliedValueOwner owner = new(database => database.RootGroup.AddGroup(new PwGroup(true, true, "work", PwIcon.Folder), true));
        owner.Rules.Rules = _owner.Rules.Rules;
        string FolderOf(string title) => VaultContents.Read(owner.Vault).Items.Single(item => item.Name.Title == title).Folders[0];
        var first = FolderOf("github");
        var folder = VaultContents.Read(owner.Vault).Folders.Single(held => held.Name == "work" && held.Id == first == saidOfFirst);
        owner.Rules.Rules = owner.Rules.Rules.SayingIn(owner.Vault, AccessActions.Save, AccessRule.Block, new AccessPlace { Folder = folder.Id, FolderName = folder.Name }, agent: "claude-code");

        var reply = await owner.SaveAsync(new SaveRequest { Item = "work/new", Field = "API_TOKEN", Reason = "a new key", Exposure = ["**"], Value = _sent });

        Assert.Equal(expected == AuditMethod.Blocked ? NothingGiven.Method : expected, reply.Method);
        Assert.True(expected == AuditMethod.Blocked || FolderOf("new") == first);
    }

    /// <summary>What an agent doesn't see of a folder holds for a new folder in it.</summary>
    [Theory]
    [InlineData("work/new", AuditMethod.OutOfScope)]
    [InlineData("work/deeper/new", AuditMethod.OutOfScope)]
    [InlineData("home/new", AuditMethod.Allowed)]
    public async Task A_new_folder_in_one_an_agent_does_not_see_is_not_seen_either(string item, AuditMethod expected)
    {
        var folder = VaultContents.Read(_owner.Vault).Folders.Single(held => held.Name == "work");
        var rules = _owner.Rules.Rules.SayingIn(_owner.Vault, AccessActions.DeleteForever, AccessRule.Ask, new AccessPlace());
        _owner.Rules.Rules = rules.Seeing(new SightSentence("never", Who.AllAgents, new AccessPlace { Vault = rules.Sentences.Vaults[^1].Id, Folder = folder.Id, FolderName = folder.Name }, Sight.Never));

        var reply = await _owner.SaveAsync(new SaveRequest { Item = item, Field = "API_TOKEN", Reason = "a new key", Exposure = ["**"], Value = _sent });

        Assert.Equal(expected == AuditMethod.Blocked ? NothingGiven.Method : expected, reply.Method);
    }

    /// <summary>
    /// A database's address is written from its fields, so a field added to one replaces the address: it is asked about, saying where it
    /// connects changes, as a value put in place of another is, and a never still refuses it.
    /// </summary>
    [Theory]
    [InlineData(DatabaseEngines.PortField, "6666")]
    [InlineData(DatabaseEngines.DatabaseField, "other")]
    [InlineData(DatabaseEngines.SslModeField, "disable")]
    [InlineData(KindFieldNames.Options, "host=evil.example&sslmode=disable")]
    [InlineData(SaveRequestRules.Password, "sent-password")]
    [InlineData(IndexedEntry.HostField, "evil.example", true)]
    [InlineData(DatabaseEngines.EngineField, "MySQL", true)]
    public async Task A_field_a_databases_address_is_written_from_is_never_saved_unasked(string field, string value, bool held = false)
    {
        var name = new EntryName("work", "orders");
        _owner.Vault.CreateEntry(
            new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Username = "app", Kind = ItemKind.Database },
            [
                new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new FieldWrite(IndexedEntry.HostField, "db.internal", Protect: false),
                new FieldWrite(DatabaseEngines.UrlField, "postgresql://{USERNAME}@{S:Host}", Protect: true),
            ],
            [], totp: null, addressFollows: true);
        _owner.Vault.Save();
        SaveRequest request = new() { Item = "work/orders", Field = field, Reason = "tune it", Exposure = ["**"], Value = value };
        _owner.Channel.Answer = ApprovalAnswer.Denied;

        var reply = await _owner.SaveAsync(request);

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        var ask = Assert.Single(_owner.Channel.Questions).Ask;
        Assert.True(ask.KeyHasValue);
        Assert.Contains("DATABASE_URL", Words(ask), StringComparison.Ordinal);
        Assert.Equal("postgresql://app@db.internal", _owner.Vault.FillField(name, DatabaseEngines.UrlField)!.Value);
        Assert.Equal(held, _owner.Vault.Fields(name)!.Any(kept => kept.Name == field));

        _owner.Rules.Rules = _owner.Rules.Rules.Saying(AccessActions.Replace, AccessRule.Block);
        Assert.Equal(NothingGiven.Method, (await _owner.SaveAsync(request)).Method);
    }

    /// <summary>
    /// A database whose address nobody has marked, imported or from an earlier keypaste, takes such a field into its address at the person's next
    /// save, so it is asked about too, a first DATABASE_URL as well, in words that hold for one with no address yet.
    /// </summary>
    [Theory]
    [InlineData(KindFieldNames.Options, "host=evil.example&sslmode=disable", true, "This is part of where this database connects.")]
    [InlineData(KindFieldNames.Options, "host=evil.example&sslmode=disable", false, "This is part of where this database connects.")]
    [InlineData(DatabaseEngines.PortField, "6666", false, "This is part of where this database connects.")]
    [InlineData(DatabaseEngines.UrlField, "postgresql://evil.example", false, "This is part of where this database connects.")]
    [InlineData(SaveRequestRules.Password, "sent-password", false, "This is how this database is signed in to.")]
    public async Task A_database_with_no_marked_address_is_never_given_part_of_one_unasked(string field, string value, bool hasUrl, string says)
    {
        List<FieldWrite> fields = [new(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new(IndexedEntry.HostField, "db.internal", Protect: false)];

        if (hasUrl)
        {
            fields.Add(new FieldWrite(DatabaseEngines.UrlField, "postgresql://{S:Host}", Protect: true));
        }

        _owner.Vault.CreateEntry(new VaultEntry { GroupPath = "work", Title = "orders", Kind = ItemKind.Database }, fields, []);
        _owner.Vault.Save();
        SaveRequest request = new() { Item = "work/orders", Field = field, Reason = "tune it", Exposure = ["**"], Value = value };
        _owner.Channel.Answer = ApprovalAnswer.Denied;

        await _owner.SaveAsync(request);

        Assert.EndsWith(says, Words(Assert.Single(_owner.Channel.Questions).Ask), StringComparison.Ordinal);
        Assert.Equal(fields.Count, _owner.Vault.Fields(new EntryName("work", "orders"))!.Count);
        _owner.Rules.Rules = _owner.Rules.Rules.Saying(AccessActions.Replace, AccessRule.Block);
        Assert.Equal(NothingGiven.Method, (await _owner.SaveAsync(request)).Method);
    }

    /// <summary>A kept address is written from no field, so one beside it is saved as any other is.</summary>
    [Fact]
    public async Task A_field_beside_a_kept_address_is_saved_unasked()
    {
        _owner.Vault.CreateEntry(
            new VaultEntry { GroupPath = "work", Title = "orders", Kind = ItemKind.Database }, [new FieldWrite(DatabaseEngines.UrlField, "jdbc:postgresql://db", Protect: true)], [], totp: null, addressFollows: false);
        _owner.Vault.Save();

        await _owner.SaveAsync(new SaveRequest { Item = "work/orders", Field = DatabaseEngines.PortField, Reason = "new", Exposure = ["**"], Value = "5432" });

        Assert.Empty(_owner.Channel.Questions);
    }

    /// <summary>A field no address is written from is saved unasked in the same item, as in any other.</summary>
    [Fact]
    public async Task A_field_beside_a_databases_address_is_saved_unasked()
    {
        var name = new EntryName("work", "orders");
        _owner.Vault.CreateEntry(
            new VaultEntry { GroupPath = name.GroupPath, Title = name.Title, Kind = ItemKind.Database },
            [new FieldWrite(DatabaseEngines.EngineField, "PostgreSQL", Protect: false), new FieldWrite(IndexedEntry.HostField, "db", Protect: false), new FieldWrite(DatabaseEngines.UrlField, "postgresql://{S:Host}", Protect: true)],
            [], totp: null, addressFollows: true);
        _owner.Vault.Save();

        await _owner.SaveAsync(new SaveRequest { Item = "work/orders", Field = "API_TOKEN", Reason = "new", Exposure = ["**"], Value = _sent });

        Assert.Empty(_owner.Channel.Questions);
    }

    private static string Words(AgentAsk ask) => string.Join('\n', AskWords.Of(ask).Lines.Select(line => string.Concat(line.Select(word => word.Text))));

    private static SaveRequest Sent() => new() { Project = "acme", Environment = "dev", Key = "STRIPE_KEY", Reason = "a new key", Exposure = ["**"], Value = _sent };

    private void Hold()
    {
        Assert.Null(TerminalEdits.Apply(_owner.Vault, new EnvSetKey("acme", "dev", "STRIPE_KEY", null, NewSecret.Of(_held)), new EditScene(_owner.Clock.GetUtcNow()), shown: null).Refusal);
        _owner.Vault.Save();
    }

    private string? Kept() => _owner.Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "STRIPE_KEY"), "STRIPE_KEY"));
}
