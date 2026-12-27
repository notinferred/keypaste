using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Ipc;
using Keypaste.Core.Online;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What the card shows is what the edit is held to and all the terminal is told: its items by their permanent IDs, and its words.</summary>
public sealed partial class SessionAuthorityEditTests
{
    private static readonly EntryName _variables = ProjectVariables.Home("shop", "dev");

    /// <summary>Edits of an item already there.</summary>
    public static TheoryData<string> Edits() =>
    [
        "set", "set --username", "set --field", "set --generate", "rm", "rm --field", "rm --attachment", "attach", "project tag",
        "project set", "project rm", "project import", "project import --from", "share", "share revoke",
    ];

    private static TerminalEdit Existing(string what) => what switch
    {
        "set --generate" => new RotatePassword(_github, SecretRecipe.Default),
        "rm --attachment" => new RemoveAttachment("work/github", ".env"),
        "attach" => AttachFile.Of(_github, "new.txt", [1, 2, 3]),
        "project import --from" => new EnvPullFile("shop", "dev", null, string.Empty, FromItem: "work/github"),
        "share revoke" => new RevokeShare("sharelin"),
        _ => There(what),
    };

    private void AddGithub()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "old-password" });
        _vault.SetFields(_github, [new FieldWrite("KEY", "field-before")]);
        using var file = new MemoryStream("IMPORTED=1\n"u8.ToArray());
        Assert.True(_vault.AddAttachment(_github, ".env", file, out _));
    }

    private void AddLink(string id) => new ShareStore(_vault).Add(
        new ShareInfo(id, "work/github", "password", null, _fixture.Clock.GetUtcNow(), _fixture.Clock.GetUtcNow().AddHours(1), 1, false, "https://share.example"), "token");

    /// <summary>Sends an attachment's file ahead of its edit, as the command does.</summary>
    private async Task SendFileAsync(ApproverClient client, string what)
    {
        if (Existing(what) is AttachFile { Content: { } content })
        {
            var sent = await client.AddAttachmentPartAsync(new AttachmentPartRequest(content.Length, 0, content) { Vault = VaultPath, Session = "session-one" }, Token);
            Assert.NotNull(sent);
        }
    }

    private void SeedExisting()
    {
        Seed();
        _vault.RemoveEntry(_github, out _);
        AddGithub();
        AddLink("sharelink-one-0000000A");
        _vault.Save();
    }

    private void TakeAway()
    {
        _vault.RemoveEntry(_github, out _);
        _vault.RemoveEntry(_variables, out _);
        new ShareStore(_vault).Remove("sharelink-one-0000000A");
    }

    /// <summary>An edit reaches the item its card showed or nothing, though another now has the same path and the same contents.</summary>
    [Theory]
    [MemberData(nameof(Edits))]
    public async Task An_allowed_edit_writes_nothing_once_another_item_has_the_path_it_showed(string what)
    {
        SeedExisting();

        await AssertChangedWhileAsked(what, () =>
        {
            TakeAway();
            AddGithub();
            ProjectVariables.Set(_vault, "shop", "HELD", _held);
            AddLink("sharelink-two-0000000A");
        });
    }

    [Theory]
    [MemberData(nameof(Edits))]
    public async Task An_allowed_edit_writes_nothing_once_the_item_it_showed_is_gone(string what)
    {
        SeedExisting();
        await AssertChangedWhileAsked(what, TakeAway);
    }

    private async Task AssertChangedWhileAsked(string what, Action change)
    {
        byte[] left = [];
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.WhileEditing = () =>
        {
            change();
            _vault.Save();
            left = File.ReadAllBytes(VaultPath);
        };
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        await SendFileAsync(client, what);
        var reply = await client.EditAsync(Edit(Existing(what)), Token);

        Assert.False(_fixture.Channel.LastEditPrompt!.OnlyTells);
        Assert.Equal(
            (AuditDecision.Denied, AuditMethod.VaultChanged, "a person allowed it, and then: an item is gone, was renamed or was replaced, or the change is no longer the one the card showed; nothing was written"),
            (reply!.Decision, reply.Method, reply.Reason));
        Assert.Null(reply.Done);
        Assert.Equal(left, File.ReadAllBytes(VaultPath));
        Assert.NotEqual(VaultSaveStatus.Unsaved, _vault.SaveState().Status);
        Assert.Empty(Edited);
    }

    /// <summary>The control: with nothing changed meanwhile, each of the same edits is made.</summary>
    [Theory]
    [MemberData(nameof(Edits))]
    public async Task The_same_edit_is_made_when_its_item_stays(string what)
    {
        SeedExisting();
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        await SendFileAsync(client, what);
        var reply = await client.EditAsync(Edit(Existing(what)), Token);

        Assert.True(reply!.Decision == AuditDecision.Granted, reply.Reason);
    }

    /// <summary>A share reads a referenced field from the item it led to as the card came up, or nothing.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_share_of_a_referenced_field_is_held_to_the_item_it_reads(bool redirected)
    {
        var (first, second) = AddPair("same-secret-value", "same-secret-value");
        _vault.SetFields(_github, [new FieldWrite("LINK", Reference(first))]);
        _vault.Save();

        if (redirected)
        {
            _fixture.Channel.WhileEditing = () =>
            {
                _vault.SetFields(_github, [new FieldWrite("LINK", Reference(second))]);
                _vault.Save();
            };
        }

        var reply = await AllowedAsync(new CreateShare("work/github", "LINK", 3600, 1, ShareSeal.None, null, null));

        Assert.True(redirected == (reply.Method == AuditMethod.VaultChanged), reply.Reason);
        Assert.Equal(redirected ? 0 : 1, _server.Shares.Count);

        string Reference(EntryName item) => $"{{REF:P@I:{_vault.EntryUuid(item)}}}";
    }

    /// <summary>An import links each variable to the item its card named for it, whatever order the vault keeps its items in.</summary>
    [Theory]
    [InlineData("stays", true)]
    [InlineData("reordered", true)]
    [InlineData("swapped", false)]
    public async Task A_linked_import_is_held_to_the_item_each_variable_comes_from(string how, bool made)
    {
        const string A = "alpha-Xk29!fjQ-secret", B = "bravo-Zm83!wpR-secret";
        var (first, second) = AddPair(A, B);
        _vault.AddEntry(new VaultEntry { GroupPath = "elsewhere", Title = "other", Password = "x" });
        _vault.Save();
        _fixture.Channel.WhileEditing = () =>
        {
            if (how == "reordered")
            {
                Assert.Equal(OrganizeOutcome.Moved, _vault.MoveEntry(first, "elsewhere", out var away));
                Assert.Equal(OrganizeOutcome.Moved, _vault.MoveEntry(away!, "work", out _));
            }
            else if (how == "swapped")
            {
                _vault.RenameEntry(first, "between", out var between);
                _vault.RenameEntry(second, first.Title, out var now);
                _vault.RenameEntry(between!, second.Title, out var then);
                _vault.EditItem(now!, new ItemEdit { Password = A });
                _vault.EditItem(then!, new ItemEdit { Password = B });
            }

            _vault.Save();
        };

        var reply = await AllowedAsync(new EnvPullFile("shop", "dev", null, $"SMTP_PASSWORD={A}\nDB_PASSWORD={B}\n", Link: true));

        Assert.Contains("Links SMTP_PASSWORD to work/first › password rather than copying its value.", _fixture.Channel.LastEditPrompt!.Changes);
        Assert.True(made == (reply.Decision == AuditDecision.Granted), reply.Reason);
        Assert.True(made || reply.Method == AuditMethod.VaultChanged, reply.Reason);
    }

    private (EntryName First, EntryName Second) AddPair(string first, string second)
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "first", Password = first });
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "second", Password = second });
        return (new EntryName("work", "first"), new EntryName("work", "second"));
    }

    private async Task<EditReply> AllowedAsync(TerminalEdit edit)
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        return (await client.EditAsync(Edit(edit), Token))!;
    }

    [Fact]
    public async Task An_import_from_an_item_names_it_on_the_card()
    {
        SeedExisting();
        await AllowedAsync(Existing("project import --from"));
        Assert.Contains("Reads the variables from work/github.", _fixture.Channel.LastEditPrompt!.Changes);
    }

    [Theory]
    [InlineData("set")]
    [InlineData("share")]
    [InlineData("share revoke")]
    public async Task An_unsaved_change_is_not_told_without_its_line(string what)
    {
        SeedExisting();
        _vault.SetFields(_github, [new FieldWrite("KEY", "not saved")]);
        WhenReached = () => LogOpens = false;

        var reply = await AllowedAsync(Existing(what));

        Assert.Equal((AuditMethod.Failed, "the audit log could not be written", false), (reply.Method, reply.Reason, reply.Recorded));
        Assert.Equal(0, _fixture.Channel.EditAsked);
    }

    /// <summary>An answer about the vault leaves after its line, or it is the refusal every request gets while the log can't be written.</summary>
    [Theory]
    [MemberData(nameof(Guesses))]
    public async Task What_the_vault_holds_is_not_told_without_its_line(string missing, string there)
    {
        _ = there;
        Seed();
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.WhileEditing = () => LogOpens = false;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(Missing(missing)), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, "the audit log could not be written"), (reply!.Decision, reply.Method, reply.Reason));
        Assert.Null(reply.Done);
        Assert.Null(reply.Refusal);
        Assert.False(reply.Recorded);
    }

    /// <summary>A line gets the project's ID only when the answer said the project is there.</summary>
    [Theory]
    [InlineData("project rm of a value on no item", false)]
    [InlineData("project set on no item", false)]
    [InlineData("project import from no item", false)]
    [InlineData("project import of no variables", false)]
    [InlineData("project rm in no project", false)]
    [InlineData("project rm in no stage", true)]
    [InlineData("project rm of no variable", true)]
    [InlineData("project set to the value held", true)]
    [InlineData("project import of what is held", true)]
    public async Task The_line_identifies_the_project_only_when_the_answer_named_it_as_there(string missing, bool identified)
    {
        Seed();
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        await client.EditAsync(Edit(Missing(missing)), Token);

        Assert.Equal(identified, Assert.Single(_log.Lines()).GetProperty("args").TryGetProperty("project", out _));
    }

    [Theory]
    [InlineData("project set to the value held", "HELD already has this value on env/shop/variables.")]
    [InlineData("project import of what is held", "Already the same on env/shop/variables: HELD.")]
    [InlineData("project import of no variables", "The file holds no variables.")]
    [InlineData("project tag of an item with it", "work/tagged already has the tag env:shop.")]
    [InlineData("project untag of an item without it", "work/github doesn't have the tag env:shop.")]
    [InlineData("share revoke with none expired", "No share link has expired.")]
    public async Task Nothing_to_change_says_what_is_so(string missing, string said)
    {
        Seed();
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(Missing(missing)), Token);

        Assert.Equal([said, "Nothing changes. Deny tells it nothing."], _fixture.Channel.LastEditPrompt!.Changes);
        Assert.Equal($"{said} Nothing was written.", reply!.Reason);
    }

    /// <summary>Every item the terminal is about to be told of is on the card first.</summary>
    [Fact]
    public async Task The_card_names_each_item_a_title_matches_before_the_terminal_is_told()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "home", Title = "github", Password = "x" });
        _vault.Save();
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new CreateShare("github", "password", 3600, 1, ShareSeal.None, null, null)), Token);

        foreach (var path in new[] { "home/github", "work/github" })
        {
            Assert.Contains(path, reply!.Reason, StringComparison.Ordinal);
            Assert.Contains(_fixture.Channel.LastEditPrompt!.Changes, line => line.Contains(path, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task An_import_names_the_items_it_leaves_as_they_are()
    {
        Seed();
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        await client.EditAsync(Edit(new EnvPullFile("shop", "dev", null, $"HELD={_held}\nNEW=1\n")), Token);

        Assert.Contains("Already the same on env/shop/variables: HELD.", _fixture.Channel.LastEditPrompt!.Changes);
    }

    /// <summary>Names that differ only at their ends read apart on the card, and one too long to show whole says it is cut.</summary>
    [Fact]
    public async Task A_long_name_is_whole_on_the_card_or_marked_as_cut()
    {
        var start = new string('n', 200);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = start + "-one", Password = "x" });
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        await client.EditAsync(Edit(new SetFields(new EntryName("work", start + "-one"), [new FieldWrite(start + "-field", "v")])), Token);

        var prompt = _fixture.Channel.LastEditPrompt!;
        Assert.Equal($"work/{start}-one", prompt.Item);
        Assert.Contains(prompt.Changes, line => line.Contains(start + "-field", StringComparison.Ordinal));

        _fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        await client.EditAsync(Edit(new RemoveItem("work/" + new string('n', 3000))), Token);
        Assert.EndsWith("…", _fixture.Channel.LastEditPrompt!.Item, StringComparison.Ordinal);
    }
}
