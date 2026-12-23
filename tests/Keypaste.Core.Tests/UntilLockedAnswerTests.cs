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
/// How long an Always allow lasts, on the request path with a real vault, the owner's own authority and log, and only the
/// person faked: until the vault locks by default, in memory only and ended by the lock, quitting and any change to that agent's
/// rules, or until removed; answers kept before the setting existed stay; a Block and a protected item still win (THREATS.md T-14, T-73).
/// </summary>
[Trait("Level", "Integration")]
public sealed class UntilLockedAnswerTests : IDisposable
{
    private const string _agent = "claude-code";
    private const string _password = "SENTINEL-UNTIL-LOCKED-PASSWORD";
    private static readonly EntryName _github = new("work", "github");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-until-locked-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new();
    private readonly FakeAgentRules _rules = new();
    private readonly MemoryLastsNotice _notice = new();
    private readonly OwnerLog _log;
    private readonly Owner _owner;

    public UntilLockedAnswerTests()
    {
        _log = new OwnerLog(_directory);
        _owner = new Owner(this, "vault.kdbx", _channel, _rules);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _owner.Dispose();
        _log.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task A_new_install_lasts_until_the_vault_locks_and_the_prompt_names_that()
    {
        Assert.True(AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, _owner.VaultPath)).TryRead(out var read, out var problem), problem);
        _channel.Answer = ApprovalAnswer.Denied;

        await _owner.RequestAsync("work/github", "password");

        Assert.Equal(AlwaysAllowLasts.UntilLocked, read.AlwaysAllowLasts);
        Assert.Equal(AlwaysAllowLasts.UntilLocked, AgentRules.Defaults.AlwaysAllowLasts);
        Assert.True(_channel.LastPrompt!.OffersAlways);
        Assert.Equal(AlwaysAllowLasts.UntilLocked, _channel.LastPrompt.AlwaysLasts);
        Assert.False(_channel.LastPrompt.SaysLastsChanged);
    }

    [Theory]
    [InlineData(AlwaysAllowLasts.UntilLocked, AuditMethod.UntilLocked, "until-locked")]
    [InlineData(AlwaysAllowLasts.UntilRemoved, AuditMethod.Allowed, "allowed")]
    public async Task With_each_reach_an_Always_allow_releases_the_next_request_unasked_and_logs_it(AlwaysAllowLasts lasts, AuditMethod method, string wire)
    {
        _rules.Rules = AgentRules.Defaults with { AlwaysAllowLasts = lasts };
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var first = await _owner.RequestAsync("work/github", "password");
        var second = await _owner.RequestAsync("work/github", "password");

        Assert.Equal((AuditDecision.Granted, AuditMethod.Prompt, _password), (first.Decision, first.Method, first.Value));
        Assert.Equal((AuditDecision.Granted, method, _password), (second.Decision, second.Method, second.Value));
        Assert.Equal(1, _channel.Asked);
        Assert.Equal([("granted", "prompt"), ("granted", wire)], Lines());
    }

    [Fact]
    public async Task Answers_kept_before_the_upgrade_stay_and_release_after_a_lock_and_a_restart()
    {
        _rules.Rules = AgentRules.Defaults.Remembering(new RememberedAnswer(_agent, _owner.GithubId, "password", AccessRule.Allow), confirmed: true);

        var before = await _owner.RequestAsync("work/github", "password");
        _owner.Lifetime.End();
        using var restarted = new Owner(this, "vault.kdbx", _channel, _rules);
        var after = await restarted.RequestAsync("work/github", "password");

        Assert.Equal(AlwaysAllowLasts.UntilLocked, _rules.Rules.AlwaysAllowLasts);
        Assert.Equal((AuditMethod.Allowed, _password), (before.Method, before.Value));
        Assert.Equal((AuditMethod.Allowed, _password), (after.Method, after.Value));
        Assert.Equal(0, _channel.Asked);
    }

    [Fact]
    public async Task The_first_prompt_after_the_upgrade_says_the_button_now_lasts_until_lock_and_no_later_one_does()
    {
        var bob = new EntryName("work", "gitlab");
        _rules.Rules = AgentRules.Defaults.Remembering(new RememberedAnswer(_agent, $"{0:x32}", "password", AccessRule.Allow), confirmed: true);
        _channel.Answer = ApprovalAnswer.Denied;

        await _owner.RequestAsync("work/github", "password");
        var told = _channel.LastPrompt!;
        await _owner.RequestAsync($"{bob.GroupPath}/{bob.Title}", "password");

        Assert.True(told.SaysLastsChanged);
        Assert.Equal(AlwaysAllowLasts.UntilLocked, told.AlwaysLasts);
        Assert.False(_channel.LastPrompt!.SaysLastsChanged);
        Assert.True(_notice.Shown);
        Assert.Single(_rules.Rules.Answers);
    }

    [Fact]
    public async Task A_prompt_nobody_answered_leaves_the_upgrade_notice_for_the_next()
    {
        _rules.Rules = AgentRules.Defaults.Remembering(new RememberedAnswer(_agent, $"{0:x32}", "password", AccessRule.Allow), confirmed: true);
        _channel.Answer = ApprovalAnswer.TimedOut;

        await _owner.RequestAsync("work/github", "password");
        _channel.Answer = ApprovalAnswer.Denied;
        await _owner.RequestAsync("work/gitlab", "password");

        Assert.True(_channel.LastPrompt!.SaysLastsChanged);
        Assert.True(_notice.Shown);
    }

    [Fact]
    public async Task Changing_the_setting_changes_the_prompt_and_only_answers_given_afterwards()
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");

        var changed = _owner.Authority.ChangeRules("every agent", rules => rules with { AlwaysAllowLasts = AlwaysAllowLasts.UntilRemoved }, "keypaste app", out _);
        var still = await _owner.RequestAsync("work/github", "password");
        await _owner.RequestAsync("work/gitlab", "password");

        Assert.True(changed.Changed);
        Assert.Equal(AuditMethod.UntilLocked, still.Method);
        Assert.Equal(AlwaysAllowLasts.UntilRemoved, _channel.LastPrompt!.AlwaysLasts);
        Assert.Equal(_owner.Id("gitlab"), Assert.Single(_rules.Rules.Answers).Item);
    }

    [Theory]
    [InlineData(false, UntilLockedAnswers.EndedAtLock)]
    [InlineData(true, UntilLockedAnswers.EndedAtQuit)]
    public async Task An_answer_until_locked_ends_at_the_lock_and_at_quit_and_the_next_request_is_asked(bool quitting, string because)
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");

        // The same owner across both unlocks, and its end read before anything asks again: the lock alone ends it.
        _owner.Lifetime.End(quitting);
        var endedAtLock = Ended().GetProperty("reason").GetString();
        _owner.Unlock();
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var next = await _owner.RequestAsync("work/github", "password");

        Assert.Equal(because, endedAtLock);
        Assert.Equal(AuditMethod.Prompt, next.Method);
        Assert.Equal(2, _channel.Asked);
    }

    [Fact]
    public void An_answer_given_as_the_unlock_ends_is_not_held()
    {
        var answers = new UntilLockedAnswers();
        using var lifetime = new SessionLifetime("session-ending");
        answers.Serve(lifetime);

        lifetime.End();

        Assert.False(answers.Keep(new UntilLockedAnswer(_agent, $"{1:x32}", "password"), "rules", "work/github"));
        Assert.Empty(answers.Of(_agent));
    }

    [Fact]
    public async Task A_rule_change_for_the_agent_ends_its_answers_until_locked_and_the_next_request_is_asked()
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");

        _owner.Authority.ChangeRules(_agent, rules => rules.Ruling(FieldType.Note, AccessRule.Block, _agent), "keypaste app", out _);
        var endedAtChange = Ended().GetProperty("reason").GetString();
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var next = await _owner.RequestAsync("work/github", "password");

        Assert.Equal(UntilLockedAnswers.EndedByRuleChange, endedAtChange);
        Assert.Equal(AuditMethod.Prompt, next.Method);
        Assert.Equal(2, _channel.Asked);
        Assert.Empty(_owner.Authority.UntilLockedOf(_agent));
    }

    /// <summary>A change for every agent made at this owner ends the answer as it is made, not only when the next request finds the rules moved.</summary>
    [Fact]
    public async Task A_rule_changed_here_for_every_agent_ends_the_answer_at_once()
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");

        _owner.Authority.ChangeRules("every agent", rules => rules.Ruling(FieldType.Note, AccessRule.Block), "keypaste app", out _);

        Assert.Equal(UntilLockedAnswers.EndedByRuleChange, Ended().GetProperty("reason").GetString());
    }

    /// <summary>Removing an agent ends what it holds, whether or not the rules listed it before.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_the_agent_ends_its_answers_until_locked(bool listed)
    {
        _rules.Rules = listed ? AgentRules.Defaults.WithRun(_agent, run: true) : AgentRules.Defaults;
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");

        var removed = _owner.Authority.ChangeRules(_agent, rules => rules.Without(_agent), "keypaste app", out _);
        _channel.Answer = ApprovalAnswer.Denied;
        var next = await _owner.RequestAsync("work/github", "password");

        Assert.True(removed.Changed);
        Assert.Equal(UntilLockedAnswers.EndedByRuleChange, Ended().GetProperty("reason").GetString());
        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (next.Decision, next.Method));
    }

    /// <summary>The removal reaches an answer even when the rules change behind this owner, as a sealed file read afresh does.</summary>
    [Fact]
    public void Removing_a_listed_agent_moves_what_governs_it()
    {
        var listed = AgentRules.Defaults.WithRun(_agent, run: true).WithRun(_agent, run: false);

        Assert.NotEqual(listed.GoverningAgent(_agent), listed.Without(_agent).GoverningAgent(_agent));
    }

    /// <summary>
    /// A pick, held until the vault locks or kept, is followed only to an item offered now: once the picked item's field is edited into a
    /// category the agent blocks, the person picks again from the others.
    /// </summary>
    [Theory]
    [InlineData(AlwaysAllowLasts.UntilLocked)]
    [InlineData(AlwaysAllowLasts.UntilRemoved)]
    public async Task A_pick_is_not_followed_to_an_item_edited_into_a_project_its_rule_blocks(AlwaysAllowLasts lasts)
    {
        _rules.Rules = AgentRules.Defaults.Setting(new TypeRule(null, _agent, ThisVault: false, "acme-api", AccessRule.Block), AccessRule.Block, confirmed: false) with { AlwaysAllowLasts = lasts };
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        _channel.Pick = prompt => prompt.Candidates.ToList().FindIndex(candidate => candidate.Username == "bob");
        var picked = await _owner.RequestAsync("services/Mail", "DEPLOY_TOKEN");

        _owner.Tag("bob", "env:acme-api:dev");
        _channel.Answer = ApprovalAnswer.Denied;
        var after = await _owner.RequestAsync("services/Mail", "DEPLOY_TOKEN");

        Assert.Equal("SENTINEL-TOKEN-bob", picked.Value);
        Assert.Equal((AuditDecision.Denied, null), (after.Decision, after.Value));
        Assert.Equal(2, _channel.PickersAsked);
        Assert.DoesNotContain(_channel.LastPrompt!.Candidates, candidate => candidate.Username == "bob");
    }

    [Fact]
    public async Task A_rule_changed_for_every_agent_outside_this_owner_ends_the_answer_before_it_releases()
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");

        _rules.Rules = _rules.Rules.Ruling(FieldType.Text, AccessRule.Ask);
        _channel.Answer = ApprovalAnswer.Denied;
        var next = await _owner.RequestAsync("work/github", "password");

        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (next.Decision, next.Method));
        Assert.Equal(UntilLockedAnswers.EndedByRuleChange, Ended().GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Forget_ends_an_answer_until_locked_and_changes_no_rule()
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");
        var rules = _rules.Rules;

        var forgotten = _owner.Authority.ForgetUntilLocked(Assert.Single(_owner.Authority.UntilLockedOf(_agent)));
        _channel.Answer = ApprovalAnswer.ApprovedOnce;
        var next = await _owner.RequestAsync("work/github", "password");

        Assert.True(forgotten);
        Assert.Equal(AuditMethod.Prompt, next.Method);
        Assert.Equal(rules, _rules.Rules);
        Assert.Equal(UntilLockedAnswers.EndedByForget, Ended().GetProperty("reason").GetString());
        Assert.Equal("person", Ended().GetProperty("actor").GetString());
    }

    [Fact]
    public async Task Locking_one_of_two_vaults_ends_only_that_vaults_answers()
    {
        var otherChannel = new FakeChannel { Answer = ApprovalAnswer.AlwaysAllowed };
        using var other = new Owner(this, "other.kdbx", otherChannel, new FakeAgentRules());
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");
        await other.RequestAsync("work/github", "password");

        _owner.Lifetime.End();
        var stillOther = await other.RequestAsync("work/github", "password");

        Assert.Equal((AuditDecision.Granted, AuditMethod.UntilLocked), (stillOther.Decision, stillOther.Method));
        Assert.Empty(_owner.Authority.UntilLockedOf(_agent));
        Assert.Single(other.Authority.UntilLockedOf(_agent));
    }

    [Fact]
    public async Task An_answer_until_locked_changes_nothing_the_rules_hold()
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        await _owner.RequestAsync("work/github", "password");

        Assert.Equal(AgentRules.Defaults, _rules.Rules);
        Assert.Single(_owner.Authority.UntilLockedOf(_agent));
    }

    [Theory]
    [InlineData(AlwaysAllowLasts.UntilLocked)]
    [InlineData(AlwaysAllowLasts.UntilRemoved)]
    public async Task A_Block_set_afterwards_refuses_under_either_reach(AlwaysAllowLasts lasts)
    {
        _rules.Rules = AgentRules.Defaults with { AlwaysAllowLasts = lasts };
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");

        // Set beside the owner, as a sealed file read afresh would hold it, so the answer is not ended first.
        _rules.Rules = _rules.Rules
            .Forgetting(new RememberedAnswer(_agent, _owner.GithubId, "password", AccessRule.Allow))
            .Remembering(new RememberedAnswer(_agent, _owner.GithubId, "password", AccessRule.Block), confirmed: true);
        var refused = await _owner.RequestAsync("work/github", "password");

        Assert.Equal((AuditDecision.Denied, AuditMethod.Blocked, null), (refused.Decision, refused.Method, refused.Value));
        Assert.Equal(1, _channel.Asked);
    }

    [Fact]
    public async Task A_protected_item_is_never_offered_it_and_is_asked_every_time()
    {
        var home = ProjectVariables.Home("acme-api", "prod");
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var first = await _owner.RequestAsync($"{home.GroupPath}/{home.Title}", "STRIPE_SECRET_KEY");
        var offered = _channel.LastPrompt!.OffersAlways;
        _clock.Advance(TimeSpan.FromMinutes(2));
        await _owner.RequestAsync($"{home.GroupPath}/{home.Title}", "STRIPE_SECRET_KEY");

        Assert.False(offered);
        Assert.True(_channel.LastPrompt.Protected);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (first.Decision, first.Method));
        Assert.Equal(2, _channel.Asked);
        Assert.Empty(_owner.Authority.UntilLockedOf(_agent));
    }

    [Fact]
    public async Task A_linked_set_and_a_run_never_take_it_and_are_asked_every_time()
    {
        _rules.Rules = AgentRules.Defaults.WithRun(_agent, run: true);
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var set = await _owner.RequestSetAsync();
        var run = await _owner.RunAsync();
        _clock.Advance(TimeSpan.FromMinutes(2));
        await _owner.RequestSetAsync();
        await _owner.RunAsync();

        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (set.Decision, set.Method));
        Assert.Equal(AuditMethod.Prompt, run.Method);
        Assert.Equal(2, _channel.SetsAsked);
        Assert.Equal(4, _channel.Asked);
        Assert.Empty(_owner.Authority.UntilLockedOf(_agent));
    }

    [Fact]
    public async Task An_unlabelled_bridge_is_never_offered_it_and_a_forged_answer_from_one_is_refused()
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;

        var forged = await _owner.RequestAsync("work/github", "password", label: null);
        var offered = _channel.LastPrompt!.OffersAlways;
        _clock.Advance(TimeSpan.FromMinutes(2));
        await _owner.RequestAsync("work/github", "password", label: null);

        Assert.False(offered);
        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt, null), (forged.Decision, forged.Method, forged.Value));
        Assert.Equal(2, _channel.Asked);
        Assert.Empty(_owner.Authority.UntilLockedOf(_agent));
    }

    [Fact]
    public async Task Every_release_and_each_end_leaves_a_line_the_log_verify_accepts()
    {
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");
        await _owner.RequestAsync("work/github", "password");
        await _owner.RequestAsync("work/gitlab", "password");

        _owner.Lifetime.End();
        var report = AuditChainVerifier.Verify(_log.Path);

        Assert.Equal(AuditChainVerdict.Intact, report.Verdict);
        Assert.Equal(
            [("granted", "prompt"), ("granted", "until-locked"), ("granted", "prompt"), ("granted", "until-locked-ended"), ("granted", "until-locked-ended")],
            Lines());
        Assert.All(
            _log.Lines().Where(line => line.GetProperty("method").GetString() == "until-locked-ended"),
            line =>
            {
                Assert.Equal("keypaste", line.GetProperty("actor").GetString());
                Assert.Equal(_agent, line.GetProperty("args").GetProperty("agent").GetString());
                Assert.False(line.GetProperty("client").TryGetProperty("label", out _));
            });
    }

    /// <summary>The access strip's End: the agent's answers held until the vault locks end at once and are recorded, its saved rules and another agent's answers stay.</summary>
    [Fact]
    public async Task End_ends_only_the_agents_answers_until_locked_and_its_saved_rules_stay()
    {
        const string other = "cursor";
        _rules.Rules = AgentRules.Defaults.Remembering(new RememberedAnswer(_agent, _owner.Id("gitlab"), "password", AccessRule.Allow), confirmed: true);
        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");
        await _owner.RequestAsync("work/github", "password", label: other);
        var saved = _rules.Rules;

        var ended = _owner.Authority.EndUntilLocked(_agent);
        _channel.Answer = ApprovalAnswer.Denied;
        var next = await _owner.RequestAsync("work/github", "password");
        var stillSaved = await _owner.RequestAsync("work/gitlab", "password");

        Assert.Equal(1, ended);
        Assert.Equal(UntilLockedAnswers.EndedByPerson, Ended().GetProperty("reason").GetString());
        Assert.Equal("person", Ended().GetProperty("actor").GetString());
        Assert.Equal((AuditDecision.Denied, AuditMethod.Prompt), (next.Decision, next.Method));
        Assert.Equal((AuditDecision.Granted, AuditMethod.Allowed), (stillSaved.Decision, stillSaved.Method));
        Assert.Equal(saved, _rules.Rules);
        Assert.Equal(other, Assert.Single(_owner.Authority.UntilLockedHeld()).Agent);
    }

    /// <summary>What the access strip reads: every agent's answers while the vault is unlocked, a change told as an answer is given, and none once it locks.</summary>
    [Fact]
    public async Task Every_answer_held_is_listed_and_each_change_is_told_until_the_lock_ends_them()
    {
        var told = 0;
        _owner.Authority.UntilLockedChanged += (_, _) => Interlocked.Increment(ref told);
        Assert.Empty(_owner.Authority.UntilLockedHeld());

        _channel.Answer = ApprovalAnswer.AlwaysAllowed;
        await _owner.RequestAsync("work/github", "password");
        var afterAnswer = Volatile.Read(ref told);
        var held = _owner.Authority.UntilLockedHeld();
        _owner.Lifetime.End();

        Assert.Equal(1, afterAnswer);
        Assert.Equal(_agent, Assert.Single(held).Agent);
        Assert.Equal(2, Volatile.Read(ref told));
        Assert.Empty(_owner.Authority.UntilLockedHeld());
    }

    [Fact]
    public void End_for_an_agent_holding_nothing_ends_nothing_and_tells_nothing()
    {
        var answers = new UntilLockedAnswers();
        var told = 0;
        answers.Changed += (_, _) => told++;

        Assert.Equal(0, answers.EndByPerson(_agent));
        Assert.Equal(0, told);
    }

    private System.Text.Json.JsonElement Ended() =>
        Assert.Single(_log.Lines(), line => line.GetProperty("method").GetString() == "until-locked-ended");

    private List<(string Decision, string Method)> Lines() =>
        [.. _log.Lines().Select(line => (line.GetProperty("decision").GetString()!, line.GetProperty("method").GetString()!))];

    /// <summary>One vault's owner for one unlock: its vault, gate, lifetime and authority, recording in the test's log.</summary>
    private sealed class Owner : IDisposable
    {
        private readonly ApprovalGate _gate;
        private readonly Vault _vault;

        internal Owner(UntilLockedAnswerTests test, string file, FakeChannel channel, FakeAgentRules rules)
        {
            VaultPath = Path.Combine(test._directory, file);

            if (!File.Exists(VaultPath))
            {
                using var created = ClaimedVault.Create(VaultPath, EnvStoreTests.MasterPassword);
                created.AddEntry(new VaultEntry { GroupPath = _github.GroupPath, Title = _github.Title, Username = "octocat", Password = _password });
                created.AddEntry(new VaultEntry { GroupPath = "work", Title = "gitlab", Username = "octocat", Password = "SENTINEL-GITLAB" });
                ProjectVariables.Set(created, "acme-api", "DATABASE_URL", "SENTINEL-UNTIL-LOCKED-DB");
                ProjectVariables.Set(created, "acme-api", "prod", "STRIPE_SECRET_KEY", "SENTINEL-UNTIL-LOCKED-PROD");

                foreach (var account in new[] { "alice", "bob", "carol" })
                {
                    created.AddEntry(new VaultEntry { GroupPath = "services", Title = "Mail", Username = account, Password = $"SENTINEL-{account}" });
                    var mail = new EntryName("services", "Mail") { Uuid = created.ReadEntries().Single(entry => entry.Username == account).Uuid };
                    created.AddField(mail, new FieldWrite("DEPLOY_TOKEN", $"SENTINEL-TOKEN-{account}"));
                }

                created.Save();
            }

            _vault = ClaimedVault.Open(VaultPath, EnvStoreTests.MasterPassword);
            _gate = new ApprovalGate(channel, test._clock, ApprovalLimits.Default);
            Directory = test._directory;
            Authority = new SessionAuthority(
                VaultIdentity.Of(test._directory, VaultPath),
                () => Lifetime,
                new ApproverHandler(new VaultCredentialSource(() => Lifetime.IsLive ? _vault : null, test._clock), new VaultEntryNameLister(() => _vault), _gate, rules)
                {
                    LastsNotice = test._notice,
                },
                () => test._log.Log,
                new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, Lifetime) && lifetime.IsLive ? _vault : null, test._clock),
                clock: test._clock);
        }

        internal string VaultPath { get; }

        internal string Directory { get; }

        internal SessionLifetime Lifetime { get; private set; } = new($"session-{Guid.NewGuid():N}");

        internal SessionAuthority Authority { get; }

        internal string GithubId => Id("github");

        internal string Id(string title) => _vault.EntryUuid(new EntryName("work", title))!.ToLowerInvariant();

        /// <summary>Starts the next unlock under this same owner, as unlocking again after a lock does.</summary>
        internal void Unlock()
        {
            _ended.Add(Lifetime);
            Lifetime = new SessionLifetime($"session-{Guid.NewGuid():N}");
        }

        /// <summary>Tags the Mail item of one account and saves, as an edit in the app does.</summary>
        internal void Tag(string account, string tag)
        {
            var mail = new EntryName("services", "Mail") { Uuid = _vault.ReadEntries().Single(entry => entry.Username == account).Uuid };
            Assert.True(_vault.AddTag(mail, tag));
            _vault.Save();
        }

        public void Dispose()
        {
            _gate.Dispose();
            Lifetime.Dispose();
            _ended.ForEach(lifetime => lifetime.Dispose());
            _vault.Dispose();
        }

        private readonly List<SessionLifetime> _ended = [];

        internal async ValueTask<CredentialReply> RequestAsync(string entry, string field, string? label = _agent)
        {
            var (connection, session) = await AttachAsync(label);

            return await Authority.RequestAsync(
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

        internal async ValueTask<SetReply> RequestSetAsync()
        {
            var (connection, session) = await AttachAsync(_agent);

            return await Authority.RequestSetAsync(
                new SetRequest
                {
                    Items = [new SetItem("work/github", "password"), new SetItem("work/gitlab", "password")],
                    Reason = "deploy the app",
                    Exposure = ["**"],
                    ClientName = "Claude Code",
                    ClientLabel = _agent,
                    Vault = VaultPath,
                    Session = session,
                },
                connection,
                Token);
        }

        internal async ValueTask<RunReply> RunAsync()
        {
            var (connection, session) = await AttachAsync(_agent);

            return await Authority.ReleaseRunAsync(
                new RunRequest
                {
                    Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm",
                    Command = ["npm", "run", "migrate"],
                    Directory = Directory,
                    Project = "acme-api",
                    Reason = "run the pending migration",
                    Exposure = ["**"],
                    ClientName = "Claude Code",
                    ClientLabel = _agent,
                    Vault = VaultPath,
                    Session = session,
                },
                connection,
                Token);
        }

        private async ValueTask<(string Connection, string Session)> AttachAsync(string? label)
        {
            var connection = $"conn-{Guid.NewGuid():N}";
            var attached = await Authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", label) }, connection, Token);
            Assert.True(attached.Attached, attached.Reason);
            return (connection, attached.Session!);
        }
    }
}
