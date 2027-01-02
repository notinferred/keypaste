using Keypaste.Core.Approval;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The handle a search gives an item names that item and no other, whatever the item is called or wherever it is later, and one from an
/// earlier version, which was made from a name, reaches nothing.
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
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Notes", Username = "dave", Password = "dave-password" });
        _vault.Save();

        _handler = new ApproverHandler(new VaultCredentialSource(() => _vault), new VaultEntryNameLister(() => _vault), _fixture.Gate, _fixture.Rules);
        _fixture.Channel.Answer = ApprovalAnswer.ApprovedOnce;
        _fixture.Rules.Rules = TestRules.Open.Letting(FieldType.Text);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>A handle as earlier versions made them.</summary>
    private const string _earlier = "k1_0123456789abcdef";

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
        Assert.All(_vault.ReadEntries(), entry => _vault.AddTag(EntryName.Of(entry) with { Uuid = entry.Uuid }, "env:mail"));
        _vault.Save();
        var listed = await _handler.ListAsync(new NamesRequest(["**"]) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);

        Assert.Equal(
            new[] { await HandleOf("alice"), await HandleOf("bob"), await HandleOf("carol"), await HandleOf("dave") }.Order(StringComparer.Ordinal),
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
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Forum", Username = "erin", Password = "erin-password" });
        _vault.Save();

        Assert.Equal("carol-password", (await AskAsync(handle)).Value);
    }

    /// <summary>Whatever asks with it: each way in is refused before a person is asked, and says what to do.</summary>
    [Fact]
    public async Task An_earlier_handle_is_refused_and_says_what_to_do()
    {
        var carol = await HandleOf("carol");

        var asked = await AskAsync(_earlier);
        var set = await _handler.RequestSetAsync(Set(carol, _earlier), "conn-1", Token);
        var related = await _handler.FindAsync(new FindRequest(["**"], null, null, null, _earlier) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest, null), (asked.Decision, asked.Method, asked.Value));
        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (set.Decision, set.Method));
        Assert.All([asked.Reason, set.Reason], reason =>
        {
            Assert.Contains("search again with find", reason, StringComparison.Ordinal);
            Assert.Contains("ask the user to restart the AI tool", reason, StringComparison.Ordinal);
        });
        Assert.Empty(related.Found);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>A title that copies the handle of an item that is gone does not take its place.</summary>
    [Fact]
    public async Task An_item_titled_like_a_gone_items_handle_is_not_given_in_its_place()
    {
        var handle = await HandleOf("carol");
        _vault.RemoveEntry(new EntryName("services", "Forum"));
        _vault.AddEntry(new VaultEntry { Title = handle, Username = "planted", Password = "planted-password" });
        _vault.Save();

        var reply = await AskAsync(handle);

        Assert.Equal((AuditMethod.OutOfScope, null), (reply.Method, reply.Value));
        Assert.Equal(0, _fixture.Channel.Asked);
        Assert.Equal("planted-password", (await AskAsync(await HandleOf("planted"))).Value);
    }

    /// <summary>A damaged file can hold one UUID twice, and then its handle names neither item rather than either.</summary>
    [Fact]
    public async Task A_handle_two_items_hold_is_refused_and_no_person_is_asked_to_pick()
    {
        var path = Path.Combine(_directory, "damaged.kdbx");
        using (var written = ClaimedVault.Create(path, EnvStoreTests.MasterPassword))
        {
            written.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Password = "first-password" });
            written.Save();
        }

        ForeignEdit.CloneKeepingItsUuid(path, EnvStoreTests.MasterPassword, "Mail", "Twin", "second-password");
        using var damaged = ClaimedVault.Open(path, EnvStoreTests.MasterPassword);
        var handler = new ApproverHandler(new VaultCredentialSource(() => damaged), new VaultEntryNameLister(() => damaged), _fixture.Gate, _fixture.Rules);
        var handles = (await handler.FindAsync(new FindRequest(["**"], "services", null, null, null) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token)).Found.Select(found => EntryHandle.For(found.Entry.Listing.Name)).ToList();

        var reply = await handler.RequestAsync(Request(handles[0], "password", "**"), "conn-1", Token);
        var related = await handler.FindAsync(new FindRequest(["**"], null, null, null, handles[0]) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);

        Assert.Equal(2, handles.Count);
        Assert.Single(handles.Distinct());
        Assert.Equal((AuditMethod.OutOfScope, null), (reply.Method, reply.Value));
        Assert.Empty(related.Found);
        Assert.Equal(0, _fixture.Channel.Asked);
    }

    /// <summary>The path two items share still goes to the person, who can tell them apart.</summary>
    [Fact]
    public async Task A_path_two_items_answer_to_is_still_the_person_s_to_pick()
    {
        _fixture.Channel.Pick = ask => ask.Keys[1];

        Assert.Equal("bob-password", (await AskAsync("services/Mail")).Value);
        Assert.Equal(1, _fixture.Channel.PickersAsked);
    }

    /// <summary>An agent that sees one of the two is given that one, and one that sees neither is told what it is told of any item out of its sight.</summary>
    [Fact]
    public async Task A_set_naming_a_path_two_items_share_never_tells_of_one_the_agent_does_not_see()
    {
        Tag("bob", "env:mail");
        Tag("carol", "env:mail");
        _fixture.Rules.Rules = _fixture.Rules.Rules.Viewing("tag:env:mai*");
        SetRequest Asking(string entry) => Set("services/Forum", entry) with { Items = [new("services/Forum", "MAIL_TOKEN"), new(entry, "MAIL_TOKEN")] };

        var one = await _handler.RequestSetAsync(Asking("services/Mail"), "conn-1", Token);
        Untag("bob", "env:mail");
        var none = await _handler.RequestSetAsync(Asking("services/Mail"), "conn-1", Token);
        Tag("dave", "env:other");
        var hidden = await _handler.RequestSetAsync(Asking("services/Notes"), "conn-1", Token);

        Assert.Equal((AuditDecision.Granted, "bob-token"), (one.Decision, one.Fields.Count == 2 ? one.Fields[1].Value : one.Reason));
        Assert.Equal((AuditMethod.OutOfScope, hidden.Reason), (none.Method, none.Reason));
        Assert.Equal(AuditMethod.OutOfScope, hidden.Method);
    }

    [Fact]
    public async Task A_refusal_holds_however_the_item_is_named_and_leaves_the_other_item_alone()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(AuditMethod.Prompt, (await AskAsync(await HandleOf("carol"))).Method);
        Assert.Equal(AuditMethod.Cooldown, (await AskAsync("services/Forum")).Method);
        Assert.Equal(AuditMethod.Prompt, (await AskAsync(await HandleOf("dave"))).Method);
    }

    /// <summary>Refusing to pick one of two items holds that question back, and a request that names one of them asks another.</summary>
    [Fact]
    public async Task Refusing_to_pick_holds_the_pick_back()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(AuditMethod.Prompt, (await AskAsync("services/Mail")).Method);
        Assert.Equal(AuditMethod.Cooldown, (await AskAsync("services/Mail")).Method);
        Assert.Equal(AuditMethod.Prompt, (await AskAsync(await HandleOf("alice"))).Method);
    }


    [Fact]
    public async Task A_refusal_of_a_path_holds_for_its_handle()
    {
        _fixture.Channel.Answer = ApprovalAnswer.Denied;

        Assert.Equal(AuditMethod.Prompt, (await AskAsync("services/Forum")).Method);
        Assert.Equal(AuditMethod.Cooldown, (await AskAsync(await HandleOf("carol"))).Method);
    }

    [Fact]
    public async Task A_set_names_each_of_two_items_by_its_handle_and_refuses_the_path_they_share()
    {
        Tag("alice", "env:mail");
        Tag("bob", "env:mail");
        var (alice, bob) = (await HandleOf("alice"), await HandleOf("bob"));

        var both = await _handler.RequestSetAsync(Set(alice, bob), "conn-1", Token);
        var shared = await _handler.RequestSetAsync(Set("services/Mail", alice), "conn-1", Token);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (both.Decision, both.Method));
        Assert.Equal(["alice-password", "bob-password"], both.Fields.Select(field => field.Value));
        Assert.Equal((AuditDecision.Denied, AuditMethod.InvalidRequest), (shared.Decision, shared.Method));
        Assert.Contains("search with find", shared.Reason, StringComparison.Ordinal);
        Assert.Equal(1, _fixture.Channel.Asked);
    }

    [Fact]
    public async Task What_is_related_to_one_of_two_items_of_a_name_is_that_ones()
    {
        Tag("alice", "env:mail");
        Tag("carol", "env:mail");

        var alice = await _handler.FindAsync(new FindRequest(["**"], null, null, null, await HandleOf("alice")) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);
        var bob = await _handler.FindAsync(new FindRequest(["**"], null, null, null, await HandleOf("bob")) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);

        Assert.Equal(["carol"], alice.Found.Select(found => found.Entry.Username));
        Assert.Empty(bob.Found);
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
        var found = await _handler.FindAsync(new FindRequest(["**"], username, null, null, null) { ClientLabel = ApproverFixture.Agent }, "conn-1", Token);

        return EntryHandle.For(Assert.Single(found.Found).Entry.Listing.Name);
    }

    private void Untag(string username, string tag)
    {
        var entry = _vault.ReadEntries().Single(each => each.Username == username);
        _vault.RemoveTags(EntryName.Of(entry) with { Uuid = entry.Uuid }, [tag]);
        _vault.Save();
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
