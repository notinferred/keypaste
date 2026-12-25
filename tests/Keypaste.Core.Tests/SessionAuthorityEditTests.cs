using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A terminal's edit, sent over a real pipe to the vault's owner: checked before anybody is
/// asked, put to the person by name only, written and saved only once they allow it and only within the
/// live unlock, taken back when its save fails, refused while the vault differs from its file, cooled
/// with every request for more from a terminal or an agent, and recorded on a line of its own.
/// </summary>
[Trait("Level", "Integration")]
public sealed class SessionAuthorityEditTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _sentinel = "EDIT-OWNER-SENTINEL-41c7";

    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(10);
    private static readonly EntryName _github = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-authority-edit-").FullName;
    private readonly ApproverFixture _fixture = new();
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly Vault _vault;

    public SessionAuthorityEditTests()
    {
        _log = new OwnerLog(_directory);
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

    /// <summary>Runs as the owner reaches the open vault to make the edit.</summary>
    private Action? BeforeApply { get; set; }

    public void Dispose()
    {
        _vault.Dispose();
        _lifetime.Dispose();
        _log.Dispose();
        _fixture.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    private EditRequest Edit(TerminalEdit edit) => new(edit) { Vault = VaultPath, Session = "session-one" };

    private string? Password(EntryName name)
    {
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        return reopened.Find(name)?.Password;
    }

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

    [Fact]
    public async Task AnEditTheVaultRefuses_IsAnsweredWithoutAskingAnybody()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new RemoveItem("work/absent")), Token);

        Assert.Equal((AuditMethod.InvalidRequest, EditRefusalKind.NotFound), (reply!.Method, reply.Refusal));
        Assert.Equal("no item 'work/absent'", reply.Reason);
        Assert.Equal(0, _fixture.Channel.EditAsked);
    }

    [Fact]
    public async Task AnEditTheVaultAlreadyHolds_IsUnchanged_AndAsksNobody()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.EditAsync(Edit(new TagItem("billing", "dev", "work/github", Tagging: false)), Token);

        Assert.Equal(AuditMethod.Unchanged, reply!.Method);
        Assert.Equal(EditOutcome.Unchanged, reply.Done!.Outcome);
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

        var reply = await client.EditAsync(Edit(new SetPassword(_github, NewSecret.Of(_sentinel))), Token);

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

    /// <summary>
    /// A terminal's lookup says whether the path it typed names an item, asks nobody, and is recorded as an answered lookup
    /// naming that path and nothing read from the item.
    /// </summary>
    [Fact]
    public async Task ALookup_SaysWhetherTheItemExists_AsksNobody_AndIsRecordedAsALookup()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var there = await client.ItemExistsAsync(new ItemExistsRequest(_github) { Vault = VaultPath, Session = "session-one" }, Token);
        var missing = await client.ItemExistsAsync(new ItemExistsRequest(new EntryName("work", "new")) { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.Equal((true, AuditMethod.LookedUp, true), (there!.Exists, there.Method, there.Recorded));
        Assert.Equal((false, AuditMethod.LookedUp, true), (missing!.Exists, missing.Method, missing.Recorded));
        Assert.Null(_fixture.Channel.LastEditPrompt);
        Assert.Equal(
            [
                ("item_exists", "work/github", "granted", "looked-up", "a terminal asked whether the item exists: it does"),
                ("item_exists", "work/new", "granted", "looked-up", "a terminal asked whether the item exists: it does not"),
            ],
            _log.Lines().Select(line => (
                line.GetProperty("tool").GetString(),
                line.GetProperty("args").GetProperty("entry").GetString(),
                line.GetProperty("decision").GetString(),
                line.GetProperty("method").GetString(),
                line.GetProperty("reason").GetString())));
        Assert.All(_log.Lines(), line => Assert.Equal("terminal", line.GetProperty("actor").GetString()));
        Assert.DoesNotContain("old-password", _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A lookup of a path two items answer to is refused as an edit naming it is, and recorded like any other.</summary>
    [Fact]
    public async Task ALookup_OfAPathTwoItemsAnswerTo_IsARecordedRefusal()
    {
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "other-password" });
        _vault.Save();
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();

        var reply = await client.ItemExistsAsync(new ItemExistsRequest(_github) { Vault = VaultPath, Session = "session-one" }, Token);

        Assert.Equal((null, AuditMethod.InvalidRequest, EditRefusalKind.Conflict, true), (reply!.Exists, reply.Method, reply.Refusal, reply.Recorded));
        Assert.Contains("names 2 items", reply.Reason, StringComparison.Ordinal);
        var line = Assert.Single(_log.Lines());
        Assert.Equal(
            ("item_exists", "denied", "invalid-request"),
            (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
        Assert.Contains("names 2 items", line.GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.Null(_fixture.Channel.LastEditPrompt);
    }

    /// <summary>A lookup while the vault is locked, or whose line cannot be written, says nothing about the item.</summary>
    [Fact]
    public async Task ALookup_IsRefused_WhileLocked_OrUnrecorded()
    {
        await using var owner = Owner.Start(this);
        await using var client = await owner.AttachAsync();
        var asked = new ItemExistsRequest(_github) { Vault = VaultPath, Session = "session-one" };

        LogOpens = false;
        var unrecorded = await client.ItemExistsAsync(asked, Token);
        Assert.Equal((null, AuditMethod.Failed), (unrecorded!.Exists, unrecorded.Method));

        LogOpens = true;
        _lifetime.End();
        var locked = await client.ItemExistsAsync(asked, Token);

        Assert.Equal((null, AuditMethod.VaultLocked), (locked!.Exists, locked.Method));
        var line = Assert.Single(_log.Lines());
        Assert.Equal(("denied", "vault-locked"), (line.GetProperty("decision").GetString(), line.GetProperty("method").GetString()));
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
                    lifetime => ReferenceEquals(lifetime, test._lifetime) && lifetime.IsLive ? test._vault : null,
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
                    clock: test._fixture.Clock,
                    editor: editor)),
                test.VaultPath);
        }

        internal async Task<ApproverClient> AttachAsync()
        {
            var client = await ApproverClient.TryConnectAsync(_served.PipeName, _wait, Token);
            Assert.NotNull(client);
            Assert.True((await client.AttachAsync(new AttachRequest(_vault), Token))?.Attached);
            return client;
        }

        public ValueTask DisposeAsync() => _served.DisposeAsync();
    }
}
