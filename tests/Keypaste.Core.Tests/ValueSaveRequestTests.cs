using System.Text;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.AuditRecords;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The save path end to end: a real vault, the owner's own authority and log, and only the person faked. The value
/// the person enters reaches the place the agent named and never the agent, a cancel or a lock saves nothing, and a value is
/// replaced only where the prompt said it would be.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ValueSaveRequestTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _value = "SENTINEL-SAVED-VALUE-7d1f";
    private static readonly EntryName _github = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-value-save-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _rules = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;
    private bool _logOpens = true;
    private Action? _beforeApply;
    private Action? _beforeWrite;
    private bool _saveFails;

    public ValueSaveRequestTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        _vault.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Password = "old-password" });
        Assert.True(_vault.SetFields(_github, [new FieldWrite("API_TOKEN", "old-token")]));
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _channel.Type = _ => _value;
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules),
            () => _logOpens ? _log.Log : null,
            clock: _clock,
            saver: new SessionSaver(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, Write, _clock, narrate: null));
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_value_the_person_saves_reaches_the_named_place_and_never_the_agent()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] });

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, "work/github"), (reply.Decision, reply.Method, reply.Where));
        Assert.True(reply.Recorded);
        Assert.Equal(_value, Reopened(vault => vault.Find(_github)!.Password));
        Assert.Equal((AskedFor.Add, true), (_channel.LastAsk!.For, _channel.LastAsk.KeyHasValue));
        Assert.DoesNotContain(_value, Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)), StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _log.Text(), StringComparison.Ordinal);
        Assert.Equal("request_save", Assert.Single(_log.Lines()).GetProperty("tool").GetString());
        Assert.EndsWith(RequestRecords.InPlaceOfAnother, Assert.Single(_log.Lines()).GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(RequestRecords.InPlaceOfAnother, reply.Reason, StringComparison.Ordinal);
        Assert.Equal("agent", Assert.Single(_log.Lines()).GetProperty("actor").GetString());
        Assert.Equal(_vault.EntryUuid(_github), Assert.Single(_log.Lines()).GetProperty("args").GetProperty("item").GetString());
    }

    /// <summary>A yes to a typed value over another is for that one time, and the value it replaces is in the item's history.</summary>
    [Fact]
    public async Task A_value_typed_over_another_keeps_the_old_one_in_its_history_and_answers_once()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var request = new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] };

        Assert.True((await SaveAsync(request)).Replaced);
        await SaveAsync(request);

        Assert.Equal(2, _channel.Asked);
        Assert.Contains(Reopened(vault => vault.ReadHistory(_github))!, revision => revision.Fields.Password == "old-password");
    }

    /// <summary>A typed value goes where the agent asked for one, so a never on saving or on replacing refuses it unasked.</summary>
    [Theory]
    [InlineData(AccessActions.Save)]
    [InlineData(AccessActions.Replace)]
    public async Task A_never_on_saving_or_on_replacing_refuses_a_typed_value_over_another(AccessActions never)
    {
        _rules.Rules = TestRules.Open.Saying(never, AccessRule.Block);

        var reply = await SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] });

        Assert.Equal(NothingGiven.Method, reply.Method);
        Assert.Equal("blocked", _log.LastMethod);
        Assert.Equal(0, _channel.Asked);
        Assert.Equal("old-password", Reopened(vault => vault.Find(_github)!.Password));
    }

    [Fact]
    public async Task A_new_item_and_a_new_project_variable_are_created_and_said_to_be()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var item = await SaveAsync(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "new key", Exposure = ["**"] });
        var forItem = _channel.LastAsk!;
        var variable = await SaveAsync(new SaveRequest { Project = "acme-api", Environment = "dev", Key = "DATABASE_URL", Reason = "new database", Exposure = ["**"] });
        var forVariable = _channel.LastAsk!;

        Assert.Equal((AuditDecision.Granted, AuditDecision.Granted), (item.Decision, variable.Decision));
        Assert.Equal((null, false), (Assert.Single(forItem.Keys).Item, forItem.KeyHasValue));
        Assert.All(_log.Lines(), line => Assert.DoesNotContain(RequestRecords.InPlaceOfAnother, line.GetProperty("reason").GetString(), StringComparison.Ordinal));
        Assert.Equal(("acme-api", "dev"), (forVariable.In!.Project, forVariable.In.Environment));
        Assert.Equal(_value, Reopened(vault => vault.ReadField(new EntryName("work", "stripe"), "STRIPE_KEY")));
        Assert.True(Reopened(vault => vault.Fields(new EntryName("work", "stripe"))!.Single().IsProtected));
        Assert.Equal(_value, Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme-api", "DATABASE_URL"), "DATABASE_URL")));
        Assert.True(Reopened(vault => vault.Fields(EnvStore.VariableItem("acme-api", "DATABASE_URL"))!.Single().IsProtected));
    }

    [Fact]
    public async Task A_cancel_saves_nothing_and_holds_the_same_place_back()
    {
        _channel.Answer = ApprovalAnswer.Denied;

        var cancelled = await SaveAsync(new SaveRequest { Item = "work/github", Field = "API_TOKEN", Reason = "rotate", Exposure = ["**"] }, "conn-1");
        var again = await SaveAsync(new SaveRequest { Item = "work/github", Field = "API_TOKEN", Reason = "rotate", Exposure = ["**"] }, "conn-1");

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (cancelled.Decision, cancelled.Method));
        Assert.Equal(AuditMethod.Cooldown, again.Method);
        Assert.Equal(1, _channel.Asked);
        Assert.Equal("old-token", Reopened(vault => vault.ReadField(_github, "API_TOKEN")));
    }

    /// <summary>Nobody is asked for a value a read-only vault could not keep.</summary>
    [Fact]
    public async Task A_save_into_a_read_only_vault_is_refused_unasked_with_the_reason()
    {
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);

        var reply = await SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] });

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, "the vault file is read-only, so nothing is saved"), (reply.Decision, reply.Method, reply.Reason));
        Assert.Equal(0, _channel.Asked);
        Assert.Equal("denied", Assert.Single(_log.Lines()).GetProperty("decision").GetString());
    }

    /// <summary>A mark put on while the person is asked still holds, and no line says a value was saved.</summary>
    [Fact]
    public async Task A_vault_marked_read_only_while_the_person_is_asked_keeps_what_it_held()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        ReadOnlyMark? mark = null;
        _beforeApply = () => mark = ReadOnlyMark.Put(ReadOnlyMark.File, VaultPath);

        var reply = await SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] });
        mark!.Dispose();

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Contains("the vault file is read-only", reply.Reason, StringComparison.Ordinal);
        Assert.Equal("old-password", Reopened(vault => vault.Find(_github)!.Password));
        Assert.Equal("old-password", _vault.Find(_github)!.Password);
        Assert.DoesNotContain(_log.Lines(), line => line.GetProperty("decision").GetString() == "granted");
    }

    [Fact]
    public async Task A_lock_while_the_person_is_asked_saves_nothing()
    {
        _channel.Hold = true;
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var asking = SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] });
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _lifetime.End();
        var reply = await asking.WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal(AuditDecision.Denied, reply.Decision);
        Assert.Equal("old-password", Reopened(vault => vault.Find(_github)!.Password));
    }

    /// <summary>A value is replaced only where the person was told it would be: one that appeared while they were asked is not overwritten.</summary>
    [Fact]
    public async Task A_value_that_appeared_while_the_person_was_asked_is_not_replaced()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.WhileAsking = () => Assert.True(_vault.SetFields(_github, [new FieldWrite("NEW_TOKEN", "arrived-meanwhile")]));

        var reply = await SaveAsync(new SaveRequest { Item = "work/github", Field = "NEW_TOKEN", Reason = "new token", Exposure = ["**"] });

        Assert.False(_channel.LastAsk!.KeyHasValue);
        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultChanged), (reply.Decision, reply.Method));
        Assert.Equal("arrived-meanwhile", _vault.ReadField(_github, "NEW_TOKEN"));
    }

    [Fact]
    public async Task A_save_whose_line_cannot_be_written_before_the_vault_is_saved_is_made_neither_on_disk_nor_in_memory()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _beforeApply = () => _logOpens = false;

        var reply = await SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] });

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, false), (reply.Decision, reply.Method, reply.Recorded));
        Assert.Contains("nothing was changed", reply.Reason, StringComparison.Ordinal);
        Assert.Equal("old-password", _vault.Find(_github)!.Password);
        Assert.Equal("old-password", Reopened(vault => vault.Find(_github)!.Password));
        Assert.Empty(_log.Lines());
    }

    [Fact]
    public async Task A_save_that_fails_after_its_line_is_followed_by_a_line_saying_it_was_not_made()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _saveFails = true;

        var reply = await SaveAsync(new SaveRequest { Item = "work/stripe", Field = "STRIPE_KEY", Reason = "new key", Exposure = ["**"] });

        Assert.Equal((AuditDecision.Denied, AuditMethod.Failed, true), (reply.Decision, reply.Method, reply.Recorded));
        Assert.Null(_vault.Find(new EntryName("work", "stripe")));
        Assert.Null(Reopened(vault => vault.Find(new EntryName("work", "stripe"))));
        var lines = _log.Lines();
        Assert.Equal(["granted", "denied"], lines.Select(line => line.GetProperty("decision").GetString()));
        Assert.Contains("not saved", lines[1].GetProperty("reason").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain(_value, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>A lock or a reload once the line is written comes after the save has begun, which goes on: it is told and recorded as made, once.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_save_whose_line_is_written_is_made_and_never_said_not_to_be(bool reload)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _log.Log.AppendFinished += _ => (reload ? _lifetime.Withdraw : (Action)_lifetime.End)();

        var reply = await SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] });

        Assert.Equal((AuditDecision.Granted, true), (reply.Decision, reply.Recorded));
        Assert.Equal(_value, Reopened(vault => vault.Find(_github)!.Password));
        Assert.Equal("granted", Assert.Single(_log.Lines()).GetProperty("decision").GetString());
        Assert.DoesNotContain(_value, _log.Text() + Encoding.UTF8.GetString(ApproverProtocol.Encode(reply)), StringComparison.Ordinal);
    }

    /// <summary>A lock after the last check of the request and before the write reaches the vault changes nothing, and no line says it did.</summary>
    [Fact]
    public async Task A_lock_as_the_save_begins_saves_nothing_and_records_no_save()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _beforeWrite = _lifetime.End;

        var reply = await SaveAsync(new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] });

        Assert.Equal((AuditDecision.Denied, AuditMethod.VaultLocked, true), (reply.Decision, reply.Method, reply.Recorded));
        Assert.Equal("old-password", Reopened(vault => vault.Find(_github)!.Password));
        Assert.Equal("denied", Assert.Single(_log.Lines()).GetProperty("decision").GetString());
    }

    [Theory]
    [InlineData("other/**", AuditMethod.OutOfScope)]
    [InlineData("**", AuditMethod.InvalidRequest)]
    public async Task A_place_the_agent_cannot_see_or_name_is_refused_unasked(string view, AuditMethod method)
    {
        var request = method == AuditMethod.OutOfScope
            ? new SaveRequest { Item = "work/github", Field = "password", Reason = "rotate", Exposure = ["**"] }
            : new SaveRequest { Item = "work/github", Field = "password", Project = "acme-api", Reason = "both", Exposure = ["**"] };
        _rules.Rules = TestRules.Open.Viewing(view);

        var reply = await SaveAsync(request);

        Assert.Equal((AuditDecision.Denied, method), (reply.Decision, reply.Method));
        Assert.Equal(0, _channel.Asked);
    }

    [Fact]
    public void A_save_request_and_reply_survive_the_wire_and_the_reply_holds_no_value()
    {
        var request = new SaveRequest { Project = "acme-api", Environment = "dev", Key = "DATABASE_URL", Reason = "why", Exposure = ["**"], ClientLabel = "claude-code", Vault = "/v", Session = "s" };
        var reply = new SaveReply(AuditDecision.Granted, AuditMethod.Prompt, "saved") { Where = "acme-api/dev", Recorded = true, Session = "s" };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out SaveRequest? decoded));
        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(reply), out SaveReply? replied));

        Assert.Equal((request.Where, request.Named, request.ClientLabel), (decoded.Where, decoded.Named, decoded.ClientLabel));
        Assert.Equal(reply, replied);
        Assert.Equal(ApproverMessageKind.Save, ApproverProtocol.KindOf(ApproverProtocol.Encode(request)));
    }

    private AgentSave Write(SessionLifetime asked, Func<Vault, bool> apply)
    {
        _beforeWrite?.Invoke();

        if (!ReferenceEquals(asked, _lifetime) || !_lifetime.IsLive)
        {
            return new AgentSave(AgentSaveOutcome.Locked, "the vault is locked");
        }

        _beforeApply?.Invoke();

        return OwnersWrite.To(_vault, apply, _saveFails ? new AgentSave(AgentSaveOutcome.Failed, "the disk is full") : null);
    }

    private T Reopened<T>(Func<Vault, T> read)
    {
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        return read(reopened);
    }

    private async Task<SaveReply> SaveAsync(SaveRequest request, string? connection = null)
    {
        connection ??= $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", "claude-code") }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.SaveAsync(request with { ClientName = "Claude Code", ClientLabel = "claude-code", Vault = VaultPath, Session = attached.Session! }, connection, Token);
    }
}
