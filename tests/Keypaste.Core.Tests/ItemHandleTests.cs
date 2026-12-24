using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The handle a search gives an item names that item and no other, whatever the item is called or wherever it is later, and a handle made
/// from a name two items share reaches neither.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ItemHandleTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-item-handles-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly Vault _vault;
    private readonly ApproverHandler _handler;

    public ItemHandleTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = "alice", Url = "https://mail.example.com", Password = "alice-password" });
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = "bob", Password = "bob-password" });
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Forum", Username = "carol", Url = "https://forum.example.com", Password = "carol-password" });
        _vault.Save();

        _handler = new ApproverHandler(new VaultCredentialSource(() => _vault), new VaultEntryNameLister(() => _vault), _fixture.Gate, _fixture.Rules);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _fixture.Rules.Rules = AgentRules.Defaults.Allowing(FieldType.Text);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The handle earlier versions gave every item of this name.</summary>
    private static string Earlier(string group, string title) => EntryHandle.For(new EntryName(group, title));

    public void Dispose()
    {
        _vault.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Two_items_of_one_name_have_two_handles_and_each_gives_its_own_item()
    {
        var alice = await HandleOf("alice");
        var bob = await HandleOf("bob");

        Assert.NotEqual(alice, bob);
        Assert.Equal("alice-password", (await AskAsync(alice)).Value);
        Assert.Equal("bob-password", (await AskAsync(bob)).Value);
        Assert.Equal(0, _fixture.Channel.PickersAsked);
    }

    [Fact]
    public async Task A_listing_gives_the_handles_a_search_gives()
    {
        var listed = await _handler.ListAsync(new NamesRequest(["**"]), "conn-1", Token);

        Assert.Equal(
            new[] { await HandleOf("alice"), await HandleOf("bob"), await HandleOf("carol") }.Order(StringComparer.Ordinal),
            listed.Names.Select(entry => EntryHandle.For(entry.Name)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_handle_survives_a_rename_and_a_move()
    {
        var handle = await HandleOf("carol");

        Assert.Equal(OrganizeOutcome.Renamed, _vault.RenameEntry(new EntryName("services", "Forum"), "Community", out _));
        _vault.Save();
        Assert.Equal("carol-password", (await AskAsync(handle)).Value);

        _vault.AddEntry(new VaultEntry { GroupPath = "archive", Title = "Old", Password = "old-password" });
        Assert.Equal(OrganizeOutcome.Moved, _vault.MoveEntry(new EntryName("services", "Community"), "archive", out _));
        _vault.Save();
        Assert.Equal("carol-password", (await AskAsync(handle)).Value);
        Assert.Equal(handle, await HandleOf("carol"));
    }

    [Fact]
    public async Task A_handle_never_follows_the_name_to_another_item()
    {
        var handle = await HandleOf("carol");

        _vault.RenameEntry(new EntryName("services", "Forum"), "Community", out _);
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Forum", Username = "dave", Password = "dave-password" });
        _vault.Save();

        Assert.Equal("carol-password", (await AskAsync(handle)).Value);
    }

    [Fact]
    public async Task An_earlier_handle_still_names_the_one_item_of_its_name()
    {
        var reply = await AskAsync(Earlier("services", "Forum"));

        Assert.Equal((AuditDecision.Granted, "carol-password"), (reply.Decision, reply.Value));
    }

    [Fact]
    public async Task An_earlier_handle_two_items_answer_to_is_refused_and_says_what_to_do()
    {
        _fixture.Channel.Pick = _ => 0;

        var reply = await AskAsync(Earlier("services", "Mail"));

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Contains("search again with find_access", reply.Reason, StringComparison.Ordinal);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>The path two items share still goes to the person, who can tell them apart.</summary>
    [Fact]
    public async Task A_path_two_items_answer_to_is_still_the_person_s_to_pick()
    {
        _fixture.Channel.Pick = _ => 1;

        Assert.Equal("bob-password", (await AskAsync("services/Mail")).Value);
        Assert.Equal(1, _fixture.Channel.PickersAsked);
    }

    /// <summary>An agent that sees one of the two is not told there is another.</summary>
    [Fact]
    public async Task An_earlier_handle_reaches_the_one_item_of_its_name_the_agent_sees()
    {
        Tag("bob", "env:mail");

        var reply = await _handler.RequestAsync(Request(Earlier("services", "Mail"), "MAIL_TOKEN", "tag:env:mail"), "conn-1", Token);

        Assert.Equal((AuditDecision.Granted, "bob-token"), (reply.Decision, reply.Value));
        Assert.Equal(0, _fixture.Channel.PickersAsked);
    }

    [Fact]
    public async Task A_refusal_holds_however_the_item_is_named_and_leaves_the_other_item_alone()
    {
        var bob = await HandleOf("bob");
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(AuditMethod.Prompt, (await AskAsync(await HandleOf("alice"))).Method);
        Assert.Equal(AuditMethod.Cooldown, (await AskAsync("services/Mail")).Method);
        Assert.Equal(AuditMethod.Prompt, (await AskAsync(bob)).Method);
    }

    [Fact]
    public async Task Refusing_to_pick_holds_every_item_that_was_offered()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(AuditMethod.Prompt, (await AskAsync("services/Mail")).Method);
        Assert.Equal(AuditMethod.Cooldown, (await AskAsync(await HandleOf("alice"))).Method);
        Assert.Equal(AuditMethod.Cooldown, (await AskAsync(await HandleOf("bob"))).Method);
    }

    [Fact]
    public async Task A_refusal_of_a_path_holds_for_its_earlier_handle_and_its_own()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(AuditMethod.Prompt, (await AskAsync("services/Forum")).Method);
        Assert.Equal(AuditMethod.Cooldown, (await AskAsync(Earlier("services", "Forum"))).Method);
        Assert.Equal(AuditMethod.Cooldown, (await AskAsync(await HandleOf("carol"))).Method);
    }

    [Fact]
    public async Task A_set_names_each_of_two_items_by_its_handle_and_refuses_the_name_they_share()
    {
        Tag("alice", "env:mail");
        Tag("bob", "env:mail");
        var (alice, bob) = (await HandleOf("alice"), await HandleOf("bob"));

        var both = await _handler.RequestSetAsync(Set(alice, bob), "conn-1", Token);
        var shared = await _handler.RequestSetAsync(Set(Earlier("services", "Mail"), alice), "conn-1", Token);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (both.Decision, both.Method));
        Assert.Equal(["alice-password", "bob-password"], both.Fields.Select(field => field.Value));
        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (shared.Decision, shared.Method));
        Assert.Contains("search again with find_access", shared.Reason, StringComparison.Ordinal);
        Assert.Equal(1, _fixture.Channel.SetsAsked);
    }

    [Fact]
    public async Task What_is_related_to_an_earlier_handle_two_items_answer_to_is_refused()
    {
        Tag("alice", "env:mail");
        Tag("carol", "env:mail");

        var shared = await _handler.FindAsync(new FindRequest(["**"], null, null, null, Earlier("services", "Mail")), "conn-1", Token);
        var alice = await _handler.FindAsync(new FindRequest(["**"], null, null, null, await HandleOf("alice")), "conn-1", Token);

        Assert.Equal((false, AuditMethod.InvalidRequest), (shared.VaultUnlocked, shared.Refusal));
        Assert.Equal(["carol"], alice.Found.Select(found => found.Entry.Username));
    }

    private static SetRequest Set(params string[] entries) => new()
    {
        Items = [.. entries.Select(entry => new SetItem(entry, "password"))],
        Reason = "move the mailboxes",
        Exposure = ["**"],
        ClientName = "claude-code",
        ClientLabel = ApproverFixture.Agent,
    };

    private static CredentialRequest Request(string entry, string field, string exposure) => new()
    {
        Entry = entry,
        Field = field,
        Reason = "send the weekly report",
        Exposure = [exposure],
        ClientName = "claude-code",
        ClientLabel = ApproverFixture.Agent,
    };

    private async Task<CredentialReply> AskAsync(string entry) => await _handler.RequestAsync(Request(entry, "password", "**"), "conn-1", Token);

    /// <summary>The handle a search gives the item of a username.</summary>
    private async Task<string> HandleOf(string username)
    {
        var found = await _handler.FindAsync(new FindRequest(["**"], username, null, null, null), "conn-1", Token);

        return EntryHandle.For(Assert.Single(found.Found).Entry.Listing.Name);
    }

    private void Tag(string username, string tag)
    {
        var entry = _vault.ReadEntries().Single(each => each.Username == username);
        var name = EntryName.Of(entry) with { Uuid = entry.Uuid };
        Assert.True(_vault.SetFields(name, [new FieldWrite("MAIL_TOKEN", username + "-token")]));
        _vault.AddTag(name, tag);
        _vault.Save();
    }
}
