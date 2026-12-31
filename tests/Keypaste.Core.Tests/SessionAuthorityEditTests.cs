using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Online;
using Keypaste.Core.Ownership;
using Keypaste.Infrastructure;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A terminal's edit, sent over a real pipe to the vault's owner: checked as its card comes up, put to the person by name only, written and saved only once they allow it and only within the
/// live unlock, taken back when its save fails, refused while the vault differs from its file, cooled
/// with every request for more from a terminal or an agent, and recorded on a line of its own.
/// </summary>
[Trait("Level", "Integration")]
public sealed partial class SessionAuthorityEditTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _sentinel = "EDIT-OWNER-SENTINEL-41c7";
    private const string _held = "HELD-VALUE-SENTINEL-9d02";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);
    private static readonly EntryName _github = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-edit-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly OwnerLog _log;
    private readonly FakeShareServer _server = new();
    private SessionLifetime _lifetime = new("session-one");
    private readonly Vault _vault;

    public SessionAuthorityEditTests()
    {
        _log = new OwnerLog(_directory);
        TestAccount.SignIn(_directory);
        TestAccount.AgreeToTerms(_directory);
        _vault = ClaimedVault.Create(VaultPath, _master);
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "old-password" });
        _vault.Save();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private List<EditDone> Edited { get; } = [];

    /// <summary>What the owner's save does instead of saving, when a test makes it fail.</summary>
    private AgentSave? FailSaveWith { get; set; }

    /// <summary>Whether the owner's log opens, which a test closes partway through an edit.</summary>
    private bool LogOpens { get; set; } = true;

    /// <summary>How often the editor has been given the open vault.</summary>
    private int VaultReads { get; set; }

    /// <summary>Runs each time the editor is given the open vault, which is after the owner saw that its log opens.</summary>
    private Action? WhenReached { get; set; }

    /// <summary>Runs as the owner reaches the open vault to make the edit.</summary>
    private Action? BeforeApply { get; set; }

    public void Dispose()
    {
        _vault.Dispose();
        _lifetime.Dispose();
        _log.Dispose();
        _server.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private EditRequest Edit(TerminalEdit edit) => new(edit) { Vault = VaultPath, Session = "session-one" };

    private string? Password(EntryName name)
    {
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        return reopened.Find(name)?.Password;
    }

    private Vault? OpenFor(SessionLifetime lifetime) => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null;

    private AgentSave Write(SessionLifetime asked, Func<Vault, bool> apply)
    {
        if (!ReferenceEquals(asked, _lifetime) || !_lifetime.IsLive)
        {
            return new AgentSave(AgentSaveOutcome.Locked, "the vault is locked");
        }

        BeforeApply?.Invoke();

        return OwnersWrite.To(_vault, apply, FailSaveWith);
    }

    [Fact]
    public async Task An_edit_of_a_read_only_vault_is_refused_unasked_with_the_reason()
    {
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, "the vault file is read-only, so nothing was changed"), (reply!.Decision, reply.Method, reply.Reason));
        Assert.Null(_fixture.Channel.LastEditPrompt);
        Assert.Empty(Edited);
    }

    [Fact]
    public async Task AnAllowedEdit_IsSavedByTheOwner_AndRecordedByNameOnly()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (reply!.Decision, reply.Method));
        Assert.Equal(EditOutcome.Updated, reply.Done!.Outcome);
        Assert.True(reply.Recorded);
        Assert.Equal(_sentinel, Password(_github));

        var prompt = _fixture.Channel.LastEditPrompt!;
        Assert.Equal("keypaste set", prompt.Command);
        Assert.Equal("work/github", prompt.Item);
        Assert.Equal("asked from a terminal; any program you run could have typed it", prompt.OriginText);
        Assert.DoesNotContain(prompt.Changes, sentence => sentence.Contains(_sentinel, StringComparison.Ordinal));

        var line = Assert.Single(_log.Lines());
        Assert.Equal(AuditTools.Edit, line.GetProperty("tool").GetString());
        Assert.Equal("terminal", line.GetProperty("actor").GetString());
        Assert.Equal("prompt", line.GetProperty("method").GetString());
        Assert.DoesNotContain(_sentinel, _log.Text(), StringComparison.Ordinal);
        Assert.Single(Edited);
    }

    [Fact]
    public async Task APlaceholderTheValuePlants_IsNamedInThePrompt_AndNoValueIsShownOrRecorded()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        var stored = "postgres://u:{PASSWORD}@db-" + _sentinel;

        var reply = await client.EditAsync(Edit(new SetFields(_github, [new FieldWrite("DATABASE_URL", stored)])), Token);

        Assert.Equal(EditOutcome.FieldsSet, reply!.Done!.Outcome);
        Assert.Equal(stored, _vault.ReadField(_github, "DATABASE_URL"));

        var prompt = _fixture.Channel.LastEditPrompt!;
        Assert.Equal("The new value of DATABASE_URL fills in {PASSWORD} from this item when it leaves.", prompt.Changes[1]);
        Assert.DoesNotContain(prompt.Changes, sentence => sentence.Contains(_sentinel, StringComparison.Ordinal) || sentence.Contains("old-password", StringComparison.Ordinal));

        Assert.Equal(AuditTools.Edit, Assert.Single(_log.Lines()).GetProperty("tool").GetString());
        Assert.DoesNotContain(_sentinel, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain("old-password", _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADeniedEdit_WritesNothing_AndHoldsBackEveryRequestForMore()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var denied = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);
        var next = await client.EditAsync(Edit(new RemoveItem("work/github")), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (denied!.Decision, denied.Method));
        Assert.Equal(AuditMethod.Cooldown, next!.Method);
        Assert.Equal(1, _fixture.Channel.EditAsked);
        Assert.True(_fixture.Gate.IsInCooldown(ApprovalGate.AskedForMore));
        Assert.Equal("old-password", Password(_github));
    }

    /// <summary>Edits that name what the vault lacks, or can't make, or already holds, each beside one it can make.</summary>
    public static TheoryData<string, string> Guesses() => new()
    {
        { "rm", "rm" },
        { "rm --field", "rm --field" },
        { "rm --attachment", "rm" },
        { "set --field", "set --field" },
        { "set --username", "set --username" },
        { "set of a refused title", "set" },
        { "set of a path two items have", "set" },
        { "add of an item already there", "add" },
        { "project rm in no project", "project rm" },
        { "project rm in no stage", "project rm" },
        { "project rm of no variable", "project rm" },
        { "project rm of a value on no item", "project rm" },
        { "project set to the value held", "project set" },
        { "project set on no item", "project set" },
        { "project import of what is held", "project import" },
        { "project import from no item", "project import" },
        { "project import of no variables", "project import" },
        { "project tag of no item", "project tag" },
        { "project tag of an item with it", "project untag" },
        { "project untag of an item without it", "project tag" },
        { "share of no item", "share" },
        { "share of no field", "share" },
        { "share revoke of no link", "share" },
        { "share revoke with none expired", "rm" },
    };

    private static TerminalEdit Missing(string what)
    {
        var absent = new EntryName("work", "absent");

        return what switch
        {
            "rm" => new RemoveItem("work/absent"),
            "rm --field" => new RemoveField("work/github", "ABSENT"),
            "rm --attachment" => new RemoveAttachment("work/github", "absent.txt"),
            "set --field" => new SetFields(absent, [new FieldWrite("KEY", _sentinel)]),
            "set --username" => new SetDetails(absent, "alex", null, null, null),
            "set of a refused title" => new SetPassword(new EntryName("work", "absent "), NewSecret.Of(_sentinel)),
            "set of a path two items have" => new SetPassword(new EntryName("work", "twice"), NewSecret.Of(_sentinel)),
            "add of an item already there" => new AddItem(_github, string.Empty, string.Empty, string.Empty, NewSecret.Of(_sentinel)),
            "project rm in no project" => new EnvRemoveKey("absent", "dev", "HELD", null),
            "project rm in no stage" => new EnvRemoveKey("shop", "absent", "HELD", null),
            "project rm of no variable" => new EnvRemoveKey("shop", "dev", "ABSENT", null),
            "project rm of a value on no item" => new EnvRemoveKey("shop", "dev", "HELD", "work/absent"),
            "project set to the value held" => new EnvSetKey("shop", "dev", "HELD", null, NewSecret.Of(_held)),
            "project set on no item" => new EnvSetKey("shop", "dev", "NEW", "work/absent", NewSecret.Of(_sentinel)),
            "project import of what is held" => new EnvPullFile("shop", "dev", null, $"HELD={_held}\n"),
            "project import from no item" => new EnvPullFile("shop", "dev", null, string.Empty, FromItem: "work/absent"),
            "project import of no variables" => new EnvPullFile("shop", "dev", null, "# none\n"),
            "project tag of an item with it" => new TagItem("shop", "dev", "work/tagged", Tagging: true),
            "project tag of no item" => new TagItem("shop", "dev", "work/absent", Tagging: true),
            "project untag of an item without it" => new TagItem("shop", "dev", "work/github", Tagging: false),
            "share of no item" => new CreateShare("work/absent", "password", 3600, 1, ShareSeal.None, null, null),
            "share of no field" => new CreateShare("work/github", "url", 3600, 1, ShareSeal.None, null, null),
            "share revoke of no link" => new RevokeShare("zzzzzzzz"),
            "share revoke with none expired" => new ForgetExpiredShares(),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, null),
        };
    }

    private static TerminalEdit There(string what) => what switch
    {
        "rm" => new RemoveItem("work/github"),
        "rm --field" => new RemoveField("work/github", "KEY"),
        "set --field" => new SetFields(_github, [new FieldWrite("KEY", _sentinel)]),
        "set --username" => new SetDetails(_github, "alex", null, null, null),
        "set" => new SetPassword(_github, NewSecret.Of(_sentinel)),
        "add" => new AddItem(new EntryName("work", "new"), string.Empty, string.Empty, string.Empty, NewSecret.Of(_sentinel)),
        "project rm" => new EnvRemoveKey("shop", "dev", "HELD", null),
        "project set" => new EnvSetKey("shop", "dev", "HELD", null, NewSecret.Of(_sentinel)),
        "project import" => new EnvPullFile("shop", "dev", null, $"HELD={_sentinel}\n"),
        "project tag" => new TagItem("shop", "dev", "work/github", Tagging: true),
        "project untag" => new TagItem("shop", "dev", "work/tagged", Tagging: false),
        "share" => new CreateShare("work/github", "password", 3600, 1, ShareSeal.None, null, null),
        _ => throw new ArgumentOutOfRangeException(nameof(what), what, null),
    };

    private void Seed()
    {
        _vault.SetFields(_github, [new FieldWrite("KEY", "field-before")]);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "twice", Password = "one" });
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "twice", Password = "two" });
        ProjectVariables.Set(_vault, "shop", "HELD", _held);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "tagged", Password = "three" });
        _vault.AddTag(new EntryName("work", "tagged"), "env:shop");
        _vault.Save();
    }

    /// <summary>
    /// Whatever stops a request from being allowed, its answer is the same whether or not the vault has what it names: the same
    /// frame, and the same line but for what the terminal typed.
    /// </summary>
    [Theory]
    [MemberData(nameof(Guesses))]
    public async Task Until_the_person_allows_it_the_answer_is_the_same_whether_or_not_it_is_there(string missing, string there)
    {
        Seed();

        foreach (var ends in new[] { ApprovalAnswer.Denied, ApprovalAnswer.TimedOut, ApprovalAnswer.Busy, ApprovalAnswer.Cooldown, ApprovalAnswer.Failed, ApprovalAnswer.NoChannel })
        {
            _fixture.Channel.EditAnswer = ends;
            var isThere = await AnsweredAsync(There(there));
            Assert.False(_fixture.Channel.LastEditPrompt!.OnlyTells);
            Assert.Equal(isThere, await AnsweredAsync(Missing(missing)));
            Assert.True(_fixture.Channel.LastEditPrompt.OnlyTells);
        }

        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.WhileEditing = _lifetime.End;
        var locked = await AnsweredAsync(Missing(missing));
        Assert.StartsWith("Denied VaultLocked ", locked, StringComparison.Ordinal);
        _lifetime = new SessionLifetime("session-one");
        _fixture.Channel.WhileEditing = _lifetime.End;
        Assert.Equal(locked, await AnsweredAsync(There(there)));
    }

    /// <summary>What a terminal could compare: the reply it reads and the line any program can read, without what it typed itself.</summary>
    private async Task<string> AnsweredAsync(TerminalEdit edit)
    {
        _fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        var before = _log.Lines().Count;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(edit), Token);

        Assert.Null(reply!.Done);
        Assert.Null(reply.Refusal);
        var line = Assert.Single(_log.Lines().Skip(before));
        var args = line.GetProperty("args");
        Assert.False(args.TryGetProperty("project", out _), args.ToString());
        return $"{reply.Decision} {reply.Method} {reply.Reason} {reply.Recorded} | {line.GetProperty("decision").GetString()} {line.GetProperty("method").GetString()}";
    }

    /// <summary>One request, one card: it says nothing can change and why, and only an allow tells the terminal, with what to do next.</summary>
    [Theory]
    [MemberData(nameof(Guesses))]
    public async Task What_cannot_change_is_asked_once_and_told_once_allowed(string missing, string there)
    {
        _ = there;
        Seed();
        var before = File.ReadAllBytes(VaultPath);
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(Missing(missing)), Token);

        Assert.Equal(1, _fixture.Channel.EditAsked);
        var prompt = _fixture.Channel.LastEditPrompt!;
        Assert.True(prompt.OnlyTells);
        Assert.Equal("Nothing changes. Deny tells it nothing.", prompt.Changes[^1]);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Unchanged, true), (reply!.Decision, reply.Method, reply.Recorded));
        Assert.True(reply.Refusal is not null || reply.Done is { Outcome: EditOutcome.Unchanged }, reply.Reason);
        Assert.DoesNotContain(prompt.Changes.Append(reply.Reason), said => said.Contains(_sentinel, StringComparison.Ordinal) || said.Contains(_held, StringComparison.Ordinal));

        var line = Assert.Single(_log.Lines());
        Assert.Equal(("terminal_edit", "denied", "unchanged"), (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.StartsWith("nothing changed, and the terminal was told why: keypaste ", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(VaultPath));
        Assert.Empty(Edited);
    }

    [Theory]
    [InlineData("rm", "Not found: no item 'work/absent'.", "no item 'work/absent'. keypaste ls lists the items, and keypaste show one item's fields and attachments.")]
    [InlineData("rm --field", "Not found: 'work/github' has no field 'ABSENT'.", "'work/github' has no field 'ABSENT'. keypaste ls lists the items, and keypaste show one item's fields and attachments.")]
    [InlineData("set --field", "Not found: no item 'work/absent'; --field writes to an item that already exists.", "no item 'work/absent'; --field writes to an item that already exists. Create it with keypaste set first, or find its name with keypaste ls.")]
    [InlineData("set --username", "Not found: no item 'work/absent' yet; creating it needs its password, which --password asks for and --generate makes.", "no item 'work/absent' yet; creating it needs its password, which --password asks for and --generate makes")]
    [InlineData("project rm in no project", "Not found: no project 'absent'.", "no project 'absent'. keypaste project ls lists the projects, and keypaste project show one project's stages and variables.")]
    [InlineData("project set to the value held", "HELD already has this value on env/shop/variables.", "HELD already has this value on env/shop/variables. Nothing was written.")]
    public async Task What_is_not_there_is_said_on_the_card_and_to_the_terminal_with_what_to_do(string missing, string card, string told)
    {
        Seed();
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(Missing(missing)), Token);

        Assert.Equal(card, _fixture.Channel.LastEditPrompt!.Changes[0]);
        Assert.Equal(told, reply!.Reason);
    }

    /// <summary>What a terminal types can't start a line of its own on the card, or run on past reading.</summary>
    [Fact]
    public async Task A_name_no_item_has_is_cleaned_before_the_card_shows_it()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        await client.EditAsync(Edit(new RemoveItem("work/a'\r\nCreates work/b.\u202e" + new string('x', 5000))), Token);

        var prompt = _fixture.Channel.LastEditPrompt!;
        Assert.All(prompt.Changes.Append(prompt.Item), said =>
        {
            Assert.DoesNotContain(said, character => char.IsControl(character) || character == '\u202e');
            Assert.True(said.Length < 5000, $"{said.Length} characters");
        });
    }

    /// <summary>A request refused without the person never reads the vault, so not even its time tells what the vault holds.</summary>
    [Fact]
    public async Task While_a_no_holds_terminals_back_the_vault_is_not_read()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        await client.EditAsync(Edit(new RemoveItem("work/github")), Token);
        Assert.Equal(2, VaultReads);
        VaultReads = 0;

        var next = await client.EditAsync(Edit(new RemoveItem("work/github")), Token);

        Assert.Equal(AuditMethod.Cooldown, next!.Method);
        // Once to see that it is unlocked and can be saved, and never for what the edit names, which is read as a card comes up.
        Assert.Equal(1, VaultReads);
    }

    /// <summary>A password given for a new item only makes a new item, and is left unused, as the card says, on one already there.</summary>
    [Theory]
    [InlineData("new", "Creates work/new with the username 'alex' and the password the terminal sent.", _sentinel, "keypaste set creates the item with its username and password")]
    [InlineData("github", "Leaves its password as it is; the one the terminal sent was for a new item.", "old-password", "keypaste set sets the item's username")]
    public async Task APasswordForANewItemOnly_NeverReplacesOneAlreadyThere(string title, string says, string password, string logged)
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        var name = new EntryName("work", title);

        var reply = await client.EditAsync(Edit(new SetDetails(name, "alex", null, null, null) { PasswordIfNew = NewSecret.Of(_sentinel) }), Token);

        Assert.Equal(AuditDecision.Granted, reply!.Decision);
        Assert.Contains(says, _fixture.Channel.LastEditPrompt!.Changes);
        Assert.Equal(password, Password(name));
        Assert.Equal(logged, Assert.Single(_log.Lines()).GetProperty("reason").GetString());
        Assert.DoesNotContain(_sentinel, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>The question 1.0.1 and 1.0.2 asked before an edit gets the same plain refusal for any item, which their command line reads.</summary>
    [Fact]
    public async Task AnOlderCommandLinesLookup_IsRefused_TheSameForAnyItem()
    {
        await using var owner = Owner.Start(this);
        List<string> answers = [];

        foreach (var title in new[] { "github", "absent" })
        {
            await using var stream = await owner.ConnectAsync();
            using var framer = new MessageFramer(stream, ownsStream: false);
            await framer.WriteAsync(ApproverProtocol.Encode(new AttachRequest(VaultPath)), Token);
            Assert.NotNull(await framer.ReadAsync(Token));
            await framer.WriteAsync(
                JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
                {
                    ["v"] = ApproverWire.Version,
                    ["kind"] = "item-exists",
                    ["vault"] = VaultPath,
                    ["session"] = "session-one",
                    ["group"] = "work",
                    ["title"] = title,
                }),
                Token);
            answers.Add(Encoding.UTF8.GetString((await framer.ReadAsync(Token))!));
        }

        Assert.Equal(answers[0], answers[1]);
        using var answer = JsonDocument.Parse(answers[0]);
        Assert.False(answer.RootElement.TryGetProperty("exists", out _));
        Assert.Equal("invalid", answer.RootElement.GetProperty("refusal").GetString());
        Assert.Contains("update the command and run it again", answer.RootElement.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Equal(0, _fixture.Channel.EditAsked);
    }

    [Fact]
    public async Task AVaultAnotherProgramSaved_IsRefusedBeforeAnybodyIsAsked()
    {
        using (var other = ClaimedVault.Open(VaultPath, _master))
        {
            other.AddEntry(new VaultEntry { Title = "elsewhere", Password = "x" });
            other.Save();
        }

        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var asking = client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        // It waits for the vault to be reloaded first, which nobody does here.
        while (!asking.IsCompleted)
        {
            _fixture.Clock.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(TimeSpan.FromMilliseconds(10), Token);
        }

        var reply = await asking;

        Assert.Equal(AuditMethod.VaultChanged, reply!.Method);
        Assert.Equal(0, _fixture.Channel.EditAsked);
    }

    [Fact]
    public async Task AnEditWhoseSaveFails_IsTakenBackOutOfTheOpenVault()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        FailSaveWith = new AgentSave(AgentSaveOutcome.Failed, "the disk is full");
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new AddItem(new EntryName("new/group", "item"), string.Empty, string.Empty, string.Empty, NewSecret.Of(_sentinel))), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed), (reply!.Decision, reply.Method));
        Assert.Contains("the disk is full", reply.Reason, StringComparison.Ordinal);
        Assert.Null(_vault.Find(new EntryName("new/group", "item")));
        Assert.DoesNotContain("new", _vault.ReadGroupPaths());
        Assert.Equal(VaultSaveStatus.Saved, _vault.SaveState().Status);
    }

    [Fact]
    public async Task AnEditWhoseLineCannotBeWrittenBeforeTheSave_IsMadeNeitherOnDiskNorInMemory()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        BeforeApply = () => LogOpens = false;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, false), (reply!.Decision, reply.Method, reply.Recorded));
        Assert.Contains("nothing was changed", reply.Reason, StringComparison.Ordinal);
        Assert.Equal("old-password", _vault.Find(_github)!.Password);
        Assert.Equal("old-password", Password(_github));
        Assert.Empty(_log.Lines());
        Assert.Empty(Edited);
    }

    [Fact]
    public async Task AnEditWhoseSaveFailsAfterItsLine_IsFollowedByALineSayingItWasNotMade()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        FailSaveWith = new AgentSave(AgentSaveOutcome.Failed, "the disk is full");
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, true), (reply!.Decision, reply.Method, reply.Recorded));
        Assert.Equal("old-password", _vault.Find(_github)!.Password);
        Assert.Equal("old-password", Password(_github));
        Assert.Equal(["granted", "denied"], _log.Lines().Select(line => line.GetProperty("decision").GetString()));
        Assert.DoesNotContain(_sentinel, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A lock or a reload once the line is written comes after the save has begun, which goes on: it is told and recorded as made, once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnEditWhoseLineIsWritten_IsMade_AndNeverSaidNotToBe(bool reload)
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _log.Log.AppendFinished += _ => (reload ? _lifetime.Withdraw : (Action)_lifetime.End)();
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal((AuditDecision.Granted, true), (reply!.Decision, reply.Recorded));
        Assert.Equal(_sentinel, Password(_github));
        Assert.Equal("granted", Assert.Single(_log.Lines()).GetProperty("decision").GetString());
    }

    /// <summary>Details and a password that make a new item are recorded as creating it.</summary>
    [Fact]
    public async Task ANewItemsDetails_AreRecordedAsCreatingIt()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new SetDetails(new EntryName("work", "new"), "alex", null, null, NewSecret.Of(_sentinel))), Token);

        Assert.Equal(EditOutcome.Created, reply!.Done!.Outcome);
        var line = Assert.Single(_log.Lines());
        Assert.Equal("keypaste set creates the item with its username and password", line.GetProperty("reason").GetString());
        Assert.DoesNotContain(_sentinel, _log.Text(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ALockWhileThePersonIsAsked_WritesNothing()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.WhileEditing = _lifetime.End;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal(AuditMethod.VaultLocked, reply!.Method);
        Assert.Equal("old-password", Password(_github));
    }

    /// <summary>A reload withdraws the question as a lock does, keeping the session.</summary>
    [Fact]
    public async Task AReloadWhileThePersonIsAsked_WritesNothing()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.WhileEditing = _lifetime.Withdraw;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal(AuditMethod.VaultChanged, reply!.Method);
        Assert.Equal("the vault was reloaded from its file before this was saved", reply.Reason);
        Assert.Equal("old-password", Password(_github));
        Assert.True(_lifetime.IsLive);
    }

    /// <summary>
    /// A reload's withdrawal is the owner's, not a question left unanswered, so it starts no cooldown and
    /// the edit asked again at once is put to the person, as after a lock (T-11).
    /// </summary>
    [Fact]
    public async Task AnEditAskedAgainRightAfterAReload_IsAsked()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        _fixture.Channel.WhileEditing = () =>
        {
            _fixture.Channel.WhileEditing = null;
            _lifetime.Withdraw();
        };
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var withdrawn = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal(AuditMethod.VaultChanged, withdrawn!.Method);
        Assert.False(_fixture.Gate.IsInCooldown(ApprovalGate.AskedForMore));

        var again = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt), (again!.Decision, again.Method));
        Assert.Equal(2, _fixture.Channel.EditAsked);
        Assert.Equal(_sentinel, Password(_github));
    }

    [Fact]
    public async Task AGeneratedValue_IsMadeByTheOwner()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new RotatePassword(_github, SecretRecipe.Default)), Token);

        Assert.Equal(EditOutcome.Rotated, reply!.Done!.Outcome);
        Assert.Equal(20, Password(_github)!.Length);
        Assert.Contains("a generated 20-character password", _fixture.Channel.LastEditPrompt!.Changes[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOwnerThatTakesNoEdits_RefusesThem()
    {
        await using var owner = Owner.Start(this, editing: false);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new RemoveItem("work/github")), Token);

        Assert.Equal(AuditMethod.NoSession, reply!.Method);
        Assert.Equal("this keypaste process does not take changes from a terminal", reply.Reason);
        Assert.NotNull(_vault.Find(_github));
    }

    [Fact]
    public async Task AnOwnerWhoseLogWillNotOpen_RefusesAnEditBeforeAnybodyIsAsked()
    {
        _fixture.Channel.EditAnswer = ApprovalAnswer.ApprovedOnce;
        await using var owner = Owner.Start(this, audit: () => null);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new RemoveItem("work/github")), Token);

        Assert.Equal(AuditMethod.Failed, reply!.Method);
        Assert.Equal(0, _fixture.Channel.EditAsked);
        Assert.NotNull(_vault.Find(_github));
    }

    private sealed class Owner : IAsyncDisposable
    {
        private readonly ServedOwner _served;
        private readonly string _vault;

        private Owner(ServedOwner served, string vault)
        {
            _served = served;
            _vault = vault;
        }

        internal static Owner Start(SessionAuthorityEditTests test, Func<AuditLog?>? audit = null, bool editing = true)
        {
            var editor = editing
                ? new SessionEditor(
                    test._fixture.Gate,
                    lifetime =>
                    {
                        test.VaultReads++;
                        test.WhenReached?.Invoke();
                        return test.OpenFor(lifetime);
                    },
                    test.Write,
                    test._fixture.Clock,
                    narrate: null,
                    edited: test.Edited.Add)
                : null;

            return new(
                ServedOwner.Serve(new SessionAuthority(
                    VaultIdentity.Of(test._directory, test.VaultPath),
                    () => test._lifetime,
                    test._fixture.Handler,
                    audit ?? (() => test.LogOpens ? test._log.Log : null),
                    new SessionEnvironments(test._fixture.Gate, test.OpenFor, test._fixture.Clock),
                    clock: test._fixture.Clock,
                    editor: editor)
                {
                    Shares = save => new ShareService(
                        new ShareClient(test._server, ShareEndpoint.Default) { Clock = test._fixture.Clock },
                        test._fixture.Clock,
                        test._directory,
                        AuditActor.Terminal,
                        () => AuditLog.TryOpen(Path.Combine(test._directory, "shares.jsonl"), test._fixture.Clock, out var log, out _) ? log : null)
                    {
                        Save = save,
                    },
                }),
                test.VaultPath);
        }

        internal async Task<ApproverClient> AttachAsync()
        {
            var client = await ApproverClient.TryConnectAsync(_served.PipeName, _wait, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(_vault), Token))?.Attached);
            return client;
        }

        /// <summary>A connection that speaks raw frames, as an older command line would.</summary>
        internal async Task<NamedPipeClientStream> ConnectAsync()
        {
            var stream = new NamedPipeClientStream(".", _served.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await stream.ConnectAsync(_wait, Token);
            return stream;
        }

        public ValueTask DisposeAsync() => _served.DisposeAsync();
    }
}
