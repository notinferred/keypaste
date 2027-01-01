using Keypaste.Core.Approval;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Kept answers on the request path, with a real vault, the owner's own authority and log, and only the person faked.
/// The most specific answer decides, an item's field, then what the agent may do, then what all agents may; a never wins over another answer for the same place,
/// removing an answer asks again, and a lock releases nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class RememberedAnswerRequestTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _other = "cursor";
    private const string _password = "SENTINEL-REMEMBERED-PASSWORD";
    private static readonly EntryName _github = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-remembered-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _rules = new();
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;

    public RememberedAnswerRequestTests()
    {
        using (var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword))
        {
            created.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Username = "octocat", Password = _password });
            ProjectVariables.Set(created, "acme-api", "DATABASE_URL", "SENTINEL-REMEMBERED-DB");

            foreach (var account in new[] { "alice", "bob" })
            {
                created.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = account, Password = $"SENTINEL-{account}" });
            }

            created.Save();
        }

        _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules),
            () => _log.Log,
            new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, _clock),
            clock: _clock);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    private string GithubId => _vault.EntryUuid(_github)!;

    public void Dispose()
    {
        _gate.Dispose();
        _lifetime.Dispose();
        _vault.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task An_items_answer_decides_before_the_agents_which_decides_before_everyones()
    {
        var everyones = TestRules.Open.Letting(FieldType.Secret);
        var agents = everyones.Saying(FieldType.Secret, AccessRule.Ask, _agent);
        _channel.Answer = ApprovalAnswer.Denied;

        _rules.Rules = agents.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, Password, agent: _agent);
        var byItem = await RequestAsync("work/github", "password");
        _rules.Rules = agents;
        var byAgent = await RequestAsync("work/github", "password");
        _clock.Advance(TimeSpan.FromMinutes(2));
        _rules.Rules = everyones;
        var byEveryones = await RequestAsync("work/github", "password");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed, _password), (byItem.Decision, byItem.Method, byItem.Value));
        Assert.Equal("released without asking: the person set Read values to Without asking for this agent, for this field", byItem.Reason);
        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (byAgent.Decision, byAgent.Method, byAgent.Value));
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (byEveryones.Decision, byEveryones.Method));
        Assert.Equal("released without asking: the person set Read values to Without asking for all agents, for everything", byEveryones.Reason);
        Assert.Equal(1, _channel.Asked);
        Assert.Equal([("granted", "allowed"), ("denied", "prompt"), ("granted", "allowed")], Lines());
    }

    /// <summary>A never for the same field wins over a kept answer; one for a wider place gives way to it, as any more exact sentence does.</summary>
    [Fact]
    public async Task A_never_refuses_what_a_kept_answer_allows()
    {
        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, Password, agent: _agent).Saying(AccessActions.Read, AccessRule.Block, agent: _agent);
        var kept = await RequestAsync("work/github", "password");
        _rules.Rules = _rules.Rules.SayingIn(_vault, AccessActions.Read, AccessRule.Block, Password, agent: _agent);
        var reply = await RequestAsync("work/github", "password");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (kept.Decision, kept.Method));

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (reply.Decision, reply.Method, reply.Value));
        Assert.StartsWith("the person set Read values to Never for this agent, for this field", _log.LastReason, StringComparison.Ordinal);
        Assert.Equal(0, _channel.Asked);
    }

    [Fact]
    public async Task An_agents_answers_decide_nothing_for_another_agent()
    {
        _rules.Rules = TestRules.Open.Letting(FieldType.Secret, _agent).SayingIn(_vault, AccessActions.Read, AccessRule.Allow, Password, agent: _agent);
        _channel.Answer = ApprovalAnswer.Denied;

        var password = await RequestAsync("work/github", "password", _other);
        _clock.Advance(TimeSpan.FromMinutes(2));
        var variable = await RequestAsync("env/acme-api/variables", "DATABASE_URL", _other);

        Assert.Equal([NothingGiven.Method, NothingGiven.Method], [password.Method, variable.Method]);
        Assert.Equal(2, _channel.Asked);
    }

    [Fact]
    public async Task An_allow_for_all_agents_gives_nothing_to_one_without_a_name()
    {
        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, Password);
        _channel.Answer = ApprovalAnswer.Denied;

        var other = await RequestAsync("work/github", "password", _other);
        var unnamed = await RequestAsync("work/github", "password", label: null);

        Assert.Equal((AuditMethod.Allowed, _password), (other.Method, other.Value));
        Assert.Equal((AuditDecision.Denied, NothingGiven.Reason, null), (unnamed.Decision, unnamed.Reason, unnamed.Value));
        Assert.Equal(("denied", "prompt"), Lines()[^1]);
        Assert.Equal(1, _channel.Asked);
    }

    /// <summary>A card answers its request and nothing after it, whatever it sends back: no setting is written, and the next request asks again.</summary>
    [Fact]
    public async Task No_answer_to_a_card_writes_a_setting()
    {
        var before = _rules.Rules;

        foreach (var answer in Enum.GetValues<ApprovalAnswer>())
        {
            _channel.Answer = answer;
            var asked = _channel.Asked;
            await RequestAsync("work/github", "password");
            await RequestAsync("services/Mail", "password");
            await RunAsync();
            _clock.Advance(TimeSpan.FromMinutes(2));

            Assert.Equal(asked + 3, _channel.Asked);
            Assert.Same(before, _rules.Rules);
        }
    }

    /// <summary>A kept answer is for the field that was asked about: another field of the item, and a command using this one, still ask.</summary>
    [Fact]
    public async Task An_allow_covers_reading_that_field_and_nothing_else()
    {
        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, Password, agent: _agent);
        Assert.Equal(AuditMethod.Allowed, (await RequestAsync("work/github", "password")).Method);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var username = await RequestAsync("work/github", "username");
        var run = await RunAsync();

        Assert.Equal((AuditMethod.Prompt, AuditMethod.Prompt), (username.Method, run.Method));
        Assert.Equal(2, _channel.Asked);
    }

    [Fact]
    public async Task Removing_the_answer_asks_again()
    {
        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, Password, agent: _agent);
        Assert.Equal(AuditMethod.Allowed, (await RequestAsync("work/github", "password")).Method);
        _rules.Rules = _rules.Rules with { Sentences = _rules.Rules.Sentences with { Access = [.. _rules.Rules.Sentences.Access.Where(said => said.Who != Who.Agent(_agent))] } };
        _channel.Answer = ApprovalAnswer.Denied;

        var reply = await RequestAsync("work/github", "password");

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method), (reply.Decision, reply.Method));
        Assert.Equal(1, _channel.Asked);
    }

    /// <summary>An answer for reading a passkey's field that doesn't name its type leaves it refused.</summary>
    [Fact]
    public async Task A_passkey_stays_refused_under_an_answer_that_does_not_name_it()
    {
        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, new AccessPlace { Item = GithubId }, agent: _agent);

        var reply = await RequestAsync("work/github", "KPEX_PASSKEY_PRIVATE_KEY_PEM");

        Assert.Equal((AuditDecision.Denied, NothingGiven.Method, null), (reply.Decision, reply.Method, reply.Value));
        Assert.Equal(0, _channel.Asked);
    }

    /// <summary>An allow an earlier version kept with a pick reads that item, asked for by the same name or by its own handle, and settles nothing else.</summary>
    [Fact]
    public async Task A_kept_pick_settles_that_name_for_that_agent_and_field()
    {
        PickBobAlways();

        var again = await RequestAsync("services/Mail", "password");
        var byItem = await RequestAsync(TestItems.HandleOf(new EntryName("services", "Mail") { Uuid = Uuid("bob") }), "password");

        Assert.Equal((AuditMethod.Allowed, "SENTINEL-bob"), (again.Method, again.Value));
        Assert.Equal((AuditMethod.Allowed, "SENTINEL-bob"), (byItem.Method, byItem.Value));
        Assert.Equal(0, _channel.PickersAsked);

        _channel.Answer = ApprovalAnswer.Denied;
        Assert.Null((await RequestAsync("services/Mail", "username")).Value);
        Assert.Null((await RequestAsync("services/Mail", "password", label: "codex")).Value);
        Assert.Equal(2, _channel.PickersAsked);
    }

    /// <summary>What the person picked among is not what answers to the name once an item is added, renamed or removed.</summary>
    [Theory]
    [InlineData("added")]
    [InlineData("renamed")]
    [InlineData("removed")]
    public async Task A_pick_is_asked_again_once_other_items_answer_to_the_name(string change)
    {
        _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = "carol", Password = "SENTINEL-carol" });
        _vault.Save();
        PickBobAlways();
        Assert.Equal(AuditMethod.Allowed, (await RequestAsync("services/Mail", "password")).Method);
        EntryName carol = new("services", "Mail") { Uuid = Uuid("carol") };

        switch (change)
        {
            case "added":
                _vault.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = "dave", Password = "SENTINEL-dave" });
                break;
            case "renamed":
                Assert.Equal(OrganizeOutcome.Renamed, _vault.RenameEntry(carol, "Post", out _));
                break;
            default:
                _vault.RemoveEntry(carol);
                break;
        }

        _vault.Save();
        _channel.Answer = ApprovalAnswer.Denied;
        var asked = await RequestAsync("services/Mail", "password");

        Assert.Equal((NothingGiven.Method, null), (asked.Method, asked.Value));
        Assert.Equal(1, _channel.PickersAsked);
    }

    [Fact]
    public async Task A_pick_is_asked_again_once_its_answer_is_taken_back()
    {
        PickBobAlways();
        Assert.Equal(AuditMethod.Allowed, (await RequestAsync("services/Mail", "password")).Method);
        _rules.Rules = _rules.Rules with { Sentences = _rules.Rules.Sentences with { Access = [.. _rules.Rules.Sentences.Access.Where(said => said.Answer != AccessRule.Allow)] } };
        _channel.Answer = ApprovalAnswer.Denied;

        var asked = await RequestAsync("services/Mail", "password");

        Assert.Equal((NothingGiven.Method, null), (asked.Method, asked.Value));
        Assert.Equal(1, _channel.PickersAsked);
    }

    /// <summary>A never over a picked item leaves the pick to nobody: the other item is asked about, and the picked one is refused.</summary>
    [Fact]
    public async Task A_never_over_a_picked_item_ends_what_the_pick_let_through()
    {
        PickBobAlways();
        Assert.Equal(AuditMethod.Allowed, (await RequestAsync("services/Mail", "password")).Method);
        _rules.Rules = _rules.Rules.SayingIn(_vault, AccessActions.Read, AccessRule.Block, new AccessPlace { Item = Uuid("bob"), Field = RequestSubject.OfField("password") }, agent: _agent);
        _channel.Answer = ApprovalAnswer.Denied;

        var byName = await RequestAsync("services/Mail", "password");
        var byItem = await RequestAsync(TestItems.HandleOf(new EntryName("services", "Mail") { Uuid = Uuid("bob") }), "password");

        Assert.Equal((NothingGiven.Method, null), (byName.Method, byName.Value));
        Assert.Equal((NothingGiven.Method, null), (byItem.Method, byItem.Value));
    }

    // As an earlier version kept it: an allow for the item, with the pick it settles.
    private void PickBobAlways()
    {
        var items = _vault.ReadEntries().Where(name => name.GroupPath == "services" && name.Title == "Mail").Select(name => name.Uuid!);
        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, new AccessPlace { Item = Uuid("bob"), Field = RequestSubject.OfField("password") }, _agent, pick: AccessSentence.PickOf("services/Mail", items, Uuid("bob")));
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
    }

    /// <summary>An item set to never is left out of the pick, and the one that is left is asked about by itself.</summary>
    [Fact]
    public async Task An_item_set_to_never_is_not_offered_among_those_that_share_a_name()
    {
        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Block, new AccessPlace { Item = Uuid("bob") }, agent: _agent);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RequestAsync("services/Mail", "password");

        Assert.Equal(("SENTINEL-alice", AuditMethod.Prompt), (reply.Value, reply.Method));
        Assert.Equal(0, _channel.PickersAsked);
    }

    [Fact]
    public async Task A_lock_releases_nothing_under_a_kept_answer_and_keeps_none_it_withdrew()
    {
        _channel.Hold = true;
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var before = _rules.Rules.Sentences;

        var asking = RequestAsync("work/github", "password");
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _lifetime.End();
        var withdrawn = await asking.AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token);

        Assert.Equal((AuditDecision.Denied, null), (withdrawn.Decision, withdrawn.Value));
        Assert.Equal(before, _rules.Rules.Sentences);

        _rules.Rules = TestRules.Open.SayingIn(_vault, AccessActions.Read, AccessRule.Allow, Password, agent: _agent);
        var locked = await RequestAsync("work/github", "password", attach: false);

        Assert.Equal((AuditDecision.Denied, null), (locked.Decision, locked.Value));
        Assert.Empty(_authority.Released);
    }

    [Fact]
    public async Task A_run_is_refused_a_variable_set_to_never_for_the_agent()
    {
        _rules.Rules = TestRules.Open.Saying(FieldType.Secret, AccessRule.Block, _agent);
        _channel.Answer = ApprovalAnswer.ApprovedOnce;

        var reply = await RunAsync();

        Assert.Equal((AuditMethod.OutOfScope, NothingGiven.Reason), (reply.Method, reply.Reason));
        Assert.Empty(_channel.Questions);
    }

    private AccessPlace Password => new() { Item = GithubId, Field = RequestSubject.OfField("password") };

    private string Uuid(string username) => _vault.ReadEntries().Single(entry => entry.Username == username).Uuid!;

    private async ValueTask<CredentialReply> RequestAsync(string entry, string field, string? label = _agent, bool attach = true)
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var session = "session-one";

        if (attach)
        {
            var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", label) }, connection, Token);
            Assert.True(attached.Attached, attached.Reason);
            session = attached.Session!;
        }

        return await _authority.RequestAsync(
            new CredentialRequest
            {
                Entry = entry,
                Field = field,
                Reason = "deploy the app",
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = label,
                Vault = VaultPath,
                Session = session,
            },
            connection,
            Token);
    }

    private async ValueTask<RunReply> RunAsync()
    {
        var connection = $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", _agent) }, connection, Token);

        return await _authority.ReleaseRunAsync(
            new RunRequest
            {
                Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm",
                Command = ["npm", "run", "migrate"],
                Directory = _directory,
                Project = "acme-api",
                Reason = "run the pending migration",
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = _agent,
                Vault = VaultPath,
                Session = attached.Session!,
            },
            connection,
            Token);
    }

    private List<(string Decision, string Method)> Lines() =>
        [.. _log.Lines().Select(line => (line.GetProperty("decision").GetString()!, line.GetProperty("method").GetString()!))];
}
