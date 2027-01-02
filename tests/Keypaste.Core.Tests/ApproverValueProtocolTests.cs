using System.Text;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// A request for a value end to end: a real vault, the owner's own authority and log, and only the person faked. A value the person
/// types is saved, found by its reference and never reaches the agent's reply or the log; another environment's value is theirs to use on the
/// same card; and a refusal holds the agent's next request for a value back.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ApproverValueProtocolTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _typed = "SENTINEL-TYPED-VALUE-91c2";
    private const string _held = "SENTINEL-HELD-DEV-VALUE";
    private const string _agent = "claude-code";

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-value-request-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _rules = new() { Rules = TestRules.Open.Connecting("gemini", "windsurf", "d") };
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly ApproverHandler _handler;
    private readonly SessionAuthority _authority;

    public ApproverValueProtocolTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master);
        ProjectVariables.Set(_vault, "acme", "dev", "DATABASE_URL", "postgres://dev");
        ProjectVariables.Set(_vault, "acme", "staging", "DATABASE_URL", "postgres://staging");
        ProjectVariables.Set(_vault, "acme", "prod", "DATABASE_URL", "postgres://prod");
        ProjectVariables.Set(_vault, "acme", "dev", "SHARED_KEY", _held);
        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "Stripe (test)" });
        Assert.True(_vault.SetFields(new EntryName("work", "Stripe (test)"), [new FieldWrite("STRIPE_KEY", "SENTINEL-LINKED-VALUE")]));
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _handler = new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules);
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            _handler,
            () => _log.Log,
            new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, _clock),
            clock: _clock,
            values: new SessionValues(_gate, Write, narrate: null),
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
    public async Task A_saved_value_is_found_by_its_reference_and_its_line_names_the_person_as_its_origin()
    {
        Typing(_typed);

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, ValueOutcome.Saved), (reply.Decision, reply.Outcome));
        Assert.StartsWith("kp://acme/STRIPE_KEY?id=", reply.Reference, StringComparison.Ordinal);
        Assert.Equal(_typed, Reopened(vault => vault.ReadField(EnvStore.VariableItem("acme", "STRIPE_KEY"), "STRIPE_KEY")));
        Assert.DoesNotContain(_typed, Encoding.UTF8.GetString(Sent.Frame(reply)), StringComparison.Ordinal);
        Assert.Equal(ValueRequestRules.TypedByThePerson, Assert.Single(_log.Lines()).GetProperty("origin").GetString());
        LogHoldsNo(_typed);
    }

    /// <summary>Two items sharing a folder and title refused every request for a missing value, whatever it named.</summary>
    [Theory]
    [InlineData("work")]
    [InlineData("env/acme")]
    public async Task Two_items_sharing_a_name_never_stop_a_request_for_another_value(string group)
    {
        foreach (var user in new[] { "alice", "bob" })
        {
            _vault.AddEntry(new VaultEntry { GroupPath = group, Title = "Mail", Username = user });
            var item = _vault.ReadEntries().Single(entry => entry.Username == user);
            var name = EntryName.Of(item) with { Uuid = item.Uuid };

            if (group == "work")
            {
                Assert.True(_vault.SetFields(name, [new FieldWrite("STRIPE_KEY", "SENTINEL-TWIN-" + user)]));
            }
            else
            {
                _vault.AddTag(name, "env:acme:dev");
            }
        }

        _vault.Save();
        Typing(_typed);

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, ValueOutcome.Saved), (reply.Decision, reply.Outcome));
        Assert.DoesNotContain("Mail", reply.Where, StringComparison.Ordinal);
        LogHoldsNo("SENTINEL-TWIN");
    }

    [Fact]
    public async Task Another_environments_value_is_the_persons_to_use_on_the_same_card_and_is_saved_for_this_one()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.Type = question => question.OtherValue!();

        var reply = await AskAsync("acme", "staging", "SHARED_KEY");

        Assert.Equal((AskedFor.Add, "dev"), (Assert.Single(_channel.Questions).Ask.For, _channel.LastAsk!.AlsoIn));
        Assert.Equal((AuditDecision.Granted, ValueOutcome.Reused, null), (reply.Decision, reply.Outcome, reply.Value));
        Assert.Equal(_held, Reopened(vault => EnvResolution.List(vault, "acme", "staging").Variables.Single(variable => variable.Key == "SHARED_KEY").Value));
        Assert.Equal(ValueRequestRules.FromAnotherStage, Assert.Single(_log.Lines()).GetProperty("origin").GetString());
        LogHoldsNo(_held);
    }

    [Fact]
    public async Task Another_value_typed_there_is_the_persons_own()
    {
        Typing(_typed);

        var reply = await AskAsync("acme", "staging", "SHARED_KEY");

        Assert.Equal(ValueOutcome.Saved, reply.Outcome);
        Assert.Equal(_typed, Reopened(vault => EnvResolution.List(vault, "acme", "staging").Variables.Single(variable => variable.Key == "SHARED_KEY").Value));
        Assert.Equal(ValueRequestRules.TypedByThePerson, Assert.Single(_log.Lines()).GetProperty("origin").GetString());
    }

    [Fact]
    public async Task No_value_is_offered_for_production_or_from_it()
    {
        ProjectVariables.Set(_vault, "acme", "prod", "PROD_ONLY_KEY", "SENTINEL-PROD-VALUE");
        _vault.Save();
        _channel.Answer = ApprovalAnswer.Denied;

        await AskAsync("acme", "prod", "SHARED_KEY");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        await AskAsync("acme", "dev", "PROD_ONLY_KEY");

        Assert.Equal(2, _channel.Questions.Count);
        Assert.All(_channel.Questions, question => Assert.Equal((null, null), (question.Ask.AlsoIn, question.OtherValue)));
    }

    [Fact]
    public async Task A_value_typed_for_an_agent_follows_its_rules_as_any_other()
    {
        Typing(_typed);
        await AskAsync("acme", "dev", "STRIPE_KEY");
        AllowUnasked("STRIPE_KEY");
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var asked = _channel.Asked;

        var again = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, _typed), (again.Decision, again.Method, again.Value));
        Assert.Equal(asked, _channel.Asked);
        LogHoldsNo(_typed);
    }

    [Fact]
    public async Task A_value_typed_into_a_save_request_for_an_item_s_field_is_marked_for_that_agent()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.Type = _ => _typed;

        var saved = await SaveAsync(new SaveRequest { Item = "work/Stripe (test)", Field = "SIGNING_SECRET", Reason = "store the webhook secret", Exposure = ["**"] });

        Assert.Equal(AuditDecision.Granted, saved.Decision);
        Assert.Equal(_agent, Reopened(vault => vault.TypedFor(new EntryName("work", "Stripe (test)"), "SIGNING_SECRET"))?.Agent);
    }

    [Fact]
    public async Task A_denied_name_is_asked_about_again_once_the_wait_after_it_is_over()
    {
        _channel.Answer = ApprovalAnswer.Denied;

        var denied = await AskAsync("acme", "dev", "STRIPE_KEY");
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));
        var again = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.All([denied, again], reply => Assert.Equal((AuditDecision.Denied, ValueOutcome.None, NothingGiven.Method), (reply.Decision, reply.Outcome, reply.Method)));
        Assert.Equal("prompt", _log.LastMethod);
        Assert.Equal(2, _channel.Questions.Count);
    }

    /// <summary>However often and with whatever reason an agent repeats what was denied, the person is asked once each minute at most.</summary>
    [Fact]
    public async Task An_agent_asking_for_a_denied_name_in_a_loop_reaches_the_person_once_each_wait()
    {
        _channel.Answer = ApprovalAnswer.Denied;
        await AskAsync("acme", "dev", "STRIPE_KEY", connection: "conn-1");
        const int waits = 3;

        for (var second = 1; second <= waits * (ApprovalLimits.DefaultCooldownSeconds + 1); second++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            var reply = await AskAsync("acme", "dev", "STRIPE_KEY", $"reason {second}", connection: "conn-1");

            Assert.Equal(AuditDecision.Denied, reply.Decision);
            Assert.True(reply.Method == NothingGiven.Method || reply.Method == AuditMethod.Cooldown, reply.Reason);
        }

        Assert.InRange(_channel.Questions.Count, 2, waits + 1);
    }


    /// <summary>What is said of a folder holds for a key that is to be added in it.</summary>
    [Fact]
    public async Task A_missing_key_is_refused_unasked_where_adding_to_its_folder_is_set_to_never()
    {
        Assert.Null(new EnvStore(_vault).Set("acme", "dev", "OTHER", "x").Refusal);
        _vault.Save();
        var folder = VaultContents.Read(_vault).Folders.Single(held => held.Name == "env");
        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Make, AccessRule.Block, new AccessPlace { Folder = folder.Id, FolderName = folder.Name });

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, NothingGiven.Reason), (reply.Decision, reply.Method, reply.Reason));
        Assert.Equal("blocked", _log.LastMethod);
        Assert.Empty(_channel.Questions);
    }

    [Fact]
    public async Task A_blocked_project_variable_category_refuses_without_a_prompt()
    {
        _rules.Rules = TestRules.Open.Saying(FieldType.Secret, AccessRule.Block);

        var reply = await AskAsync("acme", "dev", "STRIPE_KEY");

        Assert.Equal((AuditDecision.Denied, AuditMethod.OutOfScope), (reply.Decision, reply.Method));
        Assert.Empty(_channel.Questions);
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>A project's key asked for by name leaves the same way as a field: a lock or a reload once its line is written sends none of it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_held_value_withdrawn_after_its_line_is_not_sent(bool reload)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _log.Log.AppendFinished += Withdraw;
        await using var owner = ServedOwner.Serve(_authority);
        await using var client = await ApproverClient.TryConnectAsync(owner.PipeName, TimeSpan.FromSeconds(10), Token);
        Assert.True((await client!.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, Token))?.Attached);

        var reply = await client.RequestValueAsync(
            new ValueRequest { Project = "acme", Stage = "dev", Variable = "SHARED_KEY", Reason = "seed the database", Exposure = ["**"], ClientName = "Claude Code", ClientLabel = _agent, Vault = VaultPath, Session = _lifetime.Id },
            Token);

        Assert.Equal((AuditDecision.Denied, reload ? AuditMethod.VaultChanged : AuditMethod.VaultLocked, ValueOutcome.None, null, true), (reply!.Decision, reply.Method, reply.Outcome, reply.Value, reply.Recorded));
        Assert.Equal(["granted", "denied"], _log.Lines().Select(line => line.GetProperty("decision").GetString()));
        Assert.Empty(_authority.Released);

        void Withdraw(string? failure)
        {
            _log.Log.AppendFinished -= Withdraw;

            if (reload)
            {
                _lifetime.Withdraw();
            }
            else
            {
                _lifetime.End();
            }
        }
    }

    [Fact]
    public async Task A_value_the_vault_holds_is_asked_and_released_as_a_request_for_its_field()
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await AskAsync("acme", "dev", "SHARED_KEY");

        Assert.Equal((AuditDecision.Granted, ValueOutcome.Released, _held), (reply.Decision, reply.Outcome, reply.Value));
        Assert.Equal(AskedFor.Read, Assert.Single(_channel.Questions).Ask.For);
        Assert.Equal(AuditTools.Credential, Assert.Single(_log.Lines()).GetProperty("tool").GetString());
    }

    [Fact]
    public void A_value_request_and_reply_survive_the_wire_and_only_a_released_reply_carries_a_value()
    {
        var request = new ValueRequest { Project = "acme", Stage = "dev", Variable = "STRIPE_KEY", VariableId = "abcdefgh", Reason = "why", Exposure = ["**"], ClientLabel = _agent, Vault = "/v", Session = "s" };
        var released = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "r") { Outcome = ValueOutcome.Released, Value = _held, Recorded = true };
        var saved = new ValueReply(AuditDecision.Granted, AuditMethod.Prompt, "r") { Outcome = ValueOutcome.Saved, Value = _typed, Reference = "kp://acme/STRIPE_KEY?id=abcdefgh", Recorded = true };

        Assert.True(ApproverProtocol.TryDecode(ApproverProtocol.Encode(request), out ValueRequest? decoded));
        Assert.True(ApproverProtocol.TryDecode(Sent.Frame(released), out ValueReply? releasedBack));
        Assert.True(ApproverProtocol.TryDecode(Sent.Frame(saved), out ValueReply? savedBack));

        Assert.Equal((request.Where, request.Named, request.VariableId), (decoded.Where, decoded.Named, decoded.VariableId));
        Assert.Equal(ApproverMessageKind.Value, ApproverProtocol.KindOf(ApproverProtocol.Encode(request)));
        Assert.Equal(_held, releasedBack.Value);
        Assert.Null(savedBack.Value);
        Assert.Equal(saved.Reference, savedBack.Reference);
        Assert.DoesNotContain(_typed, Encoding.UTF8.GetString(Sent.Frame(saved)), StringComparison.Ordinal);
        Assert.DoesNotContain(_typed, saved.ToString(), StringComparison.Ordinal);
    }

    private void Typing(string value)
    {
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        _channel.Type = _ => value;
    }

    private void AllowUnasked(string field)
    {
        var item = _vault.EntryUuid(EnvStore.VariableItem("acme", field))!;
        _rules.Rules = _rules.Rules.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, new AccessPlace { Item = item, Field = field }, agent: _agent);
    }

    private void LogHoldsNo(string value)
    {
        Assert.DoesNotContain(value, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(value, File.ReadAllText(_log.Path), StringComparison.Ordinal);
    }

    private AgentSave Write(SessionLifetime asked, Func<Vault, bool> apply)
    {
        if (!ReferenceEquals(asked, _lifetime) || !_lifetime.IsLive)
        {
            return new AgentSave(AgentSaveOutcome.Locked, "the vault is locked");
        }

        return OwnersWrite.To(_vault, apply);
    }

    private T Reopened<T>(Func<Vault, T> read)
    {
        using var reopened = ClaimedVault.Open(VaultPath, _master);
        return read(reopened);
    }

    private async Task<ValueReply> AskAsync(
        string project,
        string stage,
        string variable,
        string reason = "seed the database",
        string? label = _agent,
        string client = "Claude Code",
        string? connection = null)
    {
        connection ??= $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient(client, "2.1.0", label) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.RequestValueAsync(
            new ValueRequest { Project = project, Stage = stage, Variable = variable, Reason = reason, Exposure = ["**"], ClientName = client, ClientLabel = label, Vault = VaultPath, Session = attached.Session! },
            connection,
            Token);
    }

    private async Task<SaveReply> SaveAsync(SaveRequest request)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);
        Assert.True(attached.Attached, attached.Reason);

        return await _authority.SaveAsync(request with { ClientName = "Claude Code", ClientLabel = _agent, Vault = VaultPath, Session = attached.Session! }, connection, Token);
    }

}
