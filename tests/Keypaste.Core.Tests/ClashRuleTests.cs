using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Projects;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The clash rule end to end (F.154, S-0001j): a variable two items in a stage hold with equal values runs silently; with different
/// values an agent's run waits on the person's pick on a card. It settles that run alone, and an allow an earlier version kept with a pick the agent's later runs
/// for as long as it holds; a pick made in Projects settles every run; a denial writes nothing and starts nothing.
/// </summary>
[Trait("Level", "Integration")]
public sealed class ClashRuleTests : IDisposable
{
    private const string _master = "correct horse battery staple";
    private const string _mine = "SENTINEL-CLASH-MINE";
    private const string _other = "SENTINEL-CLASH-OTHER";
    private static readonly EntryName _payments = new("work", "Payments");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-clash-").FullName;
    private readonly ManualClock _clock = new();
    private readonly FakeChannel _channel = new() { Answer = ApprovalAnswer.ApprovedOnce };
    private readonly FakeAgentRules _rules = new() { Rules = TestRules.Open };
    private readonly ApprovalGate _gate;
    private readonly Vault _vault;
    private readonly OwnerLog _log;
    private readonly SessionLifetime _lifetime = new("session-one");
    private readonly SessionAuthority _authority;

    public ClashRuleTests()
    {
        _vault = ClaimedVault.Create(VaultPath, _master, _clock);
        ProjectVariables.Set(_vault, "acme", "dev", "STRIPE_KEY", _mine);
        _vault.AddEntry(new VaultEntry { GroupPath = _payments.GroupPath, Title = _payments.Title });
        Assert.True(_vault.SetFields(_payments, [new FieldWrite("STRIPE_KEY", _other)]));
        Assert.True(_vault.AddTag(_payments, "env:acme:dev"));
        _vault.Save();
        _log = new OwnerLog(_directory);
        _gate = new ApprovalGate(_channel, _clock, ApprovalLimits.Default);
        _authority = new SessionAuthority(
            VaultIdentity.Of(_directory, VaultPath),
            () => _lifetime,
            new ApproverHandler(new VaultCredentialSource(() => _lifetime.IsLive ? _vault : null, _clock), new VaultEntryNameLister(() => _vault), _gate, _rules),
            () => _log.Log,
            new SessionEnvironments(_gate, lifetime => ReferenceEquals(lifetime, _lifetime) && lifetime.IsLive ? _vault : null, _clock),
            clock: _clock,
            values: new SessionValues(_gate, Write, narrate: null));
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
    public async Task Equal_values_on_two_items_run_silently_with_no_picker()
    {
        Assert.True(_vault.SetFields(_payments, [new FieldWrite("STRIPE_KEY", _mine)]));
        _vault.Save();

        var run = await RunAsync();

        Assert.Equal(EnvOutcome.Resolved, run.Set.Outcome);
        Assert.Equal(_mine, Assert.Single(run.Set.Variables).Value);
        Assert.Equal(0, _channel.PickersAsked);
    }

    [Fact]
    public async Task Allow_once_on_a_pick_settles_that_run_and_the_next_one_asks_again()
    {
        _channel.Pick = ask => ask.Keys.Single(key => key.Title == "Payments");

        var first = await RunAsync();
        var second = await RunAsync();

        Assert.Equal(EnvOutcome.Resolved, first.Set.Outcome);
        Assert.Equal(_other, Assert.Single(first.Set.Variables).Value);
        Assert.Equal(_other, Assert.Single(second.Set.Variables).Value);
        Assert.Equal(2, _channel.PickersAsked);
        Assert.All(_channel.Questions.Where(question => question.Ask.IsPick), question => Assert.False(question.CanGoThrough));
        var shown = _channel.Questions.First(question => question.Ask.IsPick).Ask;
        Assert.Equal((AskedFor.Pick, "acme", "dev", 2), (shown.For, shown.In!.Project, shown.In.Environment, shown.Keys.Count));
        Assert.All(shown.Keys, key => Assert.Equal("STRIPE_KEY", key.Name));
        Assert.Equal("seed the database", shown.Reason);

        Assert.Empty(Reopened(vault => ProjectRecords.Find(vault, "acme"))?.Picks ?? []);
        Assert.DoesNotContain(_rules.Rules.Sentences.Access, said => said.Picks.Count > 0);

        var lines = _log.Lines().Where(line => line.GetProperty("tool").GetString() == AuditTools.Pick).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, line => Assert.Equal(("granted", "agent"), (line.GetProperty("decision").GetString(), line.GetProperty("actor").GetString())));
        Assert.DoesNotContain(_other, _log.Text(), StringComparison.Ordinal);
        Assert.DoesNotContain(_mine, _log.Text(), StringComparison.Ordinal);
    }

    /// <summary>An allow an earlier version kept with a pick settles the agent's runs without a card until it is taken back or another item gives the variable too.</summary>
    [Fact]
    public async Task A_kept_pick_settles_runs_until_it_is_taken_back()
    {
        _channel.Pick = ask => ask.Keys.Single(key => key.Title == "Payments");
        await RunAsync();
        var asked = _channel.Questions.Count;
        List<AskedKey> keys = [.. _channel.Questions[0].Ask.Keys];
        var payments = keys.Single(key => key.Title == "Payments");
        var where = payments.In!;
        _rules.Rules = _rules.Rules.SayingIn(
            _vault,
            AccessActions.Use,
            AccessRule.Allow,
            new AccessPlace { Project = where.ProjectId, Stage = where.EnvironmentId, Names = new ProjectNames(where.Project, where.Environment) },
            "claude-code",
            pick: AccessSentence.PickOf(KpReferences.For(where.Project, where.Environment, "STRIPE_KEY"), keys.Select(key => key.Item!), $"{payments.Item}#{payments.Field.Name}"));

        var settled = await RunAsync();

        Assert.Equal((AuditMethod.Allowed, asked), (settled.Method, _channel.Questions.Count));
        Assert.Equal(_other, Assert.Single(settled.Set.Variables).Value);
        var kept = Assert.Single(_rules.Rules.Sentences.Access, said => said.Picks.Count > 0);

        _vault.AddEntry(new VaultEntry { GroupPath = "work", Title = "Third" });
        Assert.True(_vault.SetFields(new EntryName("work", "Third"), [new FieldWrite("STRIPE_KEY", "SENTINEL-CLASH-THIRD")]));
        Assert.True(_vault.AddTag(new EntryName("work", "Third"), "env:acme:dev"));
        _vault.Save();
        await RunAsync();
        Assert.Equal(2, _channel.PickersAsked);

        Assert.True(_vault.RemoveTags(new EntryName("work", "Third"), ["env:acme:dev"]));
        _vault.Save();
        _rules.Rules = _rules.Rules with { Sentences = _rules.Rules.Sentences with { Access = [.. _rules.Rules.Sentences.Access.Where(said => said.Id != kept.Id)] } };
        await RunAsync();
        Assert.Equal(3, _channel.PickersAsked);
    }

    /// <summary>Each variable of one run is its own question, so a pick's card says what the person answered for that variable alone.</summary>
    [Fact]
    public async Task A_pick_says_nothing_of_what_was_picked_for_another_variable()
    {
        ProjectVariables.Set(_vault, "acme", "dev", "MAIL_KEY", _mine);
        Assert.True(_vault.SetFields(_payments, [new FieldWrite("STRIPE_KEY", _other), new FieldWrite("MAIL_KEY", _other)]));
        _vault.Save();
        List<(string Name, bool? IsAllow)> said = [];
        _channel.Pick = ask => ask.Keys.Single(key => key.Title == "Payments");
        _channel.WhileAsking = () =>
        {
            if (_channel.Questions[^1].Ask is { IsPick: true } ask)
            {
                said.Add((ask.Keys[0].Name, CardOutlook.Current!.LastAnswer?.IsAllow));
            }
        };

        await RunAsync("conn-picks", keys: ["MAIL_KEY", "STRIPE_KEY"]);
        await RunAsync("conn-picks", keys: ["MAIL_KEY", "STRIPE_KEY"]);

        Assert.Equal([("MAIL_KEY", null), ("MAIL_KEY", true), ("STRIPE_KEY", null), ("STRIPE_KEY", true)], said.Order());
    }

    /// <summary>What was picked holds until its run is answered, so an agent told to ask again isn't asked which item a second time.</summary>
    [Fact]
    public async Task A_pick_holds_while_its_run_waits_for_its_own_card()
    {
        _gate.KeepsUnanswered = true;
        _channel.Pick = ask => ask.Keys.Single(key => key.Title == "Payments");
        _channel.WhileAsking = () => _channel.Hold = _channel.Questions.Count == 2;
        const string connection = "conn-late";

        var first = RunAsync(connection);
        await _channel.Waiting.WaitAsync(TimeSpan.FromSeconds(10), Token);
        _clock.Advance(ApprovalLimits.Default.Window);
        Assert.Equal(AuditMethod.TimedOut, (await first).Method);

        // The agent is told as the card's time ends, which can be a moment before the question is on the person's list.
        await Eventually.HoldsAsync(() => _gate.Open.Count == 1, TimeSpan.FromSeconds(10), "the question never reached the list");
        Assert.True(await _gate.ReopenAsync(_gate.Open[0], Token));
        var second = await RunAsync(connection);
        Assert.Equal((_other, 1), (Assert.Single(second.Set.Variables).Value, _channel.PickersAsked));

        // That run is over, so the same one again is asked which item anew.
        var next = await RunAsync(connection);
        Assert.Equal((_other, 2), (Assert.Single(next.Set.Variables).Value, _channel.PickersAsked));
    }

    /// <summary>One of the two gives no value: the run asks all the same, and the other one answers.</summary>
    [Theory]
    [InlineData("deleted")]
    [InlineData("expired")]
    public async Task A_run_asks_though_one_of_the_two_gives_no_value(string cause)
    {
        var home = ProjectVariables.Home("acme", "dev");

        if (cause == "expired")
        {
            _vault.SetExpiryUnchecked(home, new DateTimeOffset(2020, 1, 2, 3, 4, 5, TimeSpan.Zero));
        }
        else
        {
            Assert.True(_vault.SetFields(home, [new FieldWrite("STRIPE_KEY", "kp:///work/Gone?id=00000000000000000000000000000000#KEY")]));
        }

        _vault.Save();
        _channel.Pick = ask => ask.Keys.Single(key => key.Title == "Payments");

        var run = await RunAsync();

        Assert.Equal(1, _channel.PickersAsked);
        Assert.Equal(EnvOutcome.Resolved, run.Set.Outcome);
        Assert.Equal(_other, Assert.Single(run.Set.Variables).Value);
    }

    [Fact]
    public async Task A_denied_pick_starts_nothing_and_writes_nothing()
    {
        var run = await RunAsync();

        Assert.NotEqual(EnvOutcome.Resolved, run.Set.Outcome);
        Assert.Equal(1, _channel.PickersAsked);
        Assert.Empty(Reopened(vault => ProjectRecords.Find(vault, "acme"))?.Picks ?? []);
        Assert.Single(_channel.Questions);
    }

    [Fact]
    public void A_pick_binds_only_its_own_stage_and_a_changed_pick_replaces_it()
    {
        ProjectVariables.Set(_vault, "acme", "staging", "STRIPE_KEY", "staging-value");
        Assert.True(_vault.AddTag(_payments, "env:acme:staging"));

        var clash = Assert.Single(EnvResolution.Resolve(_vault.ReadEnvSnapshot(), "acme", "dev", null, _clock.GetUtcNow()).Clashes);
        Assert.True(ProjectRecords.Pick(_vault, clash, clash.Holders.ToList().FindIndex(holder => holder.Source.Entry == _payments)));

        Assert.Equal(_other, Assert.Single(EnvResolution.Resolve(_vault.ReadEnvSnapshot(), "acme", "dev", null, _clock.GetUtcNow()).Variables).Value);
        Assert.Single(EnvResolution.Resolve(_vault.ReadEnvSnapshot(), "acme", "staging", null, _clock.GetUtcNow()).Clashes);

        Assert.True(ProjectRecords.Pick(_vault, clash, clash.Holders.ToList().FindIndex(holder => holder.Source.Entry != _payments)));
        Assert.Equal(_mine, Assert.Single(EnvResolution.Resolve(_vault.ReadEnvSnapshot(), "acme", "dev", null, _clock.GetUtcNow()).Variables).Value);
        Assert.Single(ProjectRecords.Find(_vault, "acme")!.Picks);
    }

    /// <summary>What a screen shows and copies for a variable several items hold is what a run releases, or nothing.</summary>
    [Fact]
    public void The_item_that_answers_is_the_one_a_run_takes_the_value_from()
    {
        ProjectVariables.Set(_vault, "acme", "dev", "PORT", "8080");
        var held = EnvResolution.List(_vault, "acme", "dev").Sources;
        var clash = Assert.Single(Resolved().Clashes);
        Assert.Equal("PORT", Assert.Single(Answers()).Key);

        foreach (var index in new[] { 0, 1 })
        {
            Assert.True(ProjectRecords.Pick(_vault, clash, index));
            AssertAsARun();
            Assert.Single(held, clash.Holders[index].Source.IsSameField);
            Assert.True(clash.Holders[index].Source.IsSameField(Answers().Single(answer => answer.Key == "STRIPE_KEY")));
            Assert.False(clash.Holders[1 - index].Source.IsSameField(Answers().Single(answer => answer.Key == "STRIPE_KEY")));
        }

        Assert.True(_vault.SetFields(_payments, [new FieldWrite("STRIPE_KEY", _mine)]));
        AssertAsARun();

        EnvResolved Resolved() => EnvResolution.Resolve(_vault.ReadEnvSnapshot(), "acme", "dev", null, _clock.GetUtcNow());
        IReadOnlyList<EnvSource> Answers() => EnvResolution.Answering(_vault, "acme", "dev");
        void AssertAsARun() => Assert.Equal(
            Resolved().Sources.Select(source => (source.Key, source.Item)).Order(),
            Answers().Select(source => (source.Key, source.Item)).Order());
    }

    /// <summary>S-0001j: picks were read back one per variable, so the same item picked in a second stage dropped the first stage's pick.</summary>
    [Fact]
    public void One_item_picked_in_two_stages_keeps_both_picks()
    {
        ProjectVariables.Set(_vault, "acme", "staging", "STRIPE_KEY", "staging-value");
        Assert.True(_vault.AddTag(_payments, "env:acme:staging"));

        foreach (var stage in new[] { "dev", "staging" })
        {
            var clash = Assert.Single(EnvResolution.Resolve(_vault.ReadEnvSnapshot(), "acme", stage, null, _clock.GetUtcNow()).Clashes);
            Assert.True(ProjectRecords.Pick(_vault, clash, clash.Holders.ToList().FindIndex(holder => holder.Source.Entry == _payments)));
        }

        _vault.Save();

        Assert.Equal(2, Reopened(vault => ProjectRecords.Find(vault, "acme")!.Picks.Count));
        Assert.All(new[] { "dev", "staging" }, stage => Assert.Equal(_other, Assert.Single(Reopened(vault => EnvResolution.Resolve(vault.ReadEnvSnapshot(), "acme", stage, null, _clock.GetUtcNow()).Variables)).Value));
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
        using var reopened = ClaimedVault.Open(VaultPath, _master, _clock);
        return read(reopened);
    }

    private async Task<RunReply> RunAsync(string? id = null, string reason = "seed the database", string[]? keys = null)
    {
        var connection = id ?? $"conn-{Guid.NewGuid():N}";
        var attached = await _authority.AttachAsync(new AttachRequest(VaultPath) { Client = new AttachClient("Claude Code", "2.1.0", "claude-code") }, connection, Token);
        _clock.Advance(TimeSpan.FromSeconds(ApprovalLimits.DefaultCooldownSeconds + 1));

        return await _authority.ReleaseRunAsync(
            new RunRequest
            {
                Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm",
                Command = ["npm", "run", "seed"],
                Directory = _directory,
                Project = "acme",
                Keys = keys ?? ["STRIPE_KEY"],
                Reason = reason,
                Exposure = ["**"],
                ClientName = "Claude Code",
                ClientLabel = "claude-code",
                Vault = VaultPath,
                Session = attached.Session!,
            },
            connection,
            Token);
    }
}
