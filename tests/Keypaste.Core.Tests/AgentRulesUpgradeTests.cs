using System.Diagnostics;
using System.Text.Json;
using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Audit;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Upgrades;
using Keypaste.Local;
using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// The rules the published 1.1.2 sealed (UpgradeVaults/README.md), written once in this keypaste's form: every answer holds but a yes for web
/// requests, which none could be made of, no agent is confirmed, and a stop, a refusal or an older file leaves nothing looser.
/// </summary>
[Trait("Level", "Integration")]
public sealed class AgentRulesUpgradeTests : IDisposable
{
    private static readonly string _written = Path.Combine(AppContext.BaseDirectory, "UpgradeVaults", "v1.1.2", "rules");
    private static readonly DateTimeOffset _now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-rules-upgrade-").FullName;
    private readonly byte[] _earlier = File.ReadAllBytes(Path.Combine(_written, "agents.toml"));
    private readonly ITestOutputHelper _output;
    private string _path;
    private Vault _vault;
    private SealedAgentRules _rules;

    public AgentRulesUpgradeTests(ITestOutputHelper output)
    {
        _output = output;
        _path = Path.Combine(_directory, "vault.kdbx");
        File.Copy(Path.Combine(_written, "vault.kdbx"), _path);
        _vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        _rules = Rules();
        Directory.CreateDirectory(Path.GetDirectoryName(RulesFile.Path)!);
        File.Copy(Path.Combine(_written, "agents.id"), RulesFile.HomeIdPath);
        File.Copy(Path.Combine(_written, "agent-connections.json"), Path.Combine(_directory, "agent-connections.json"));
        File.WriteAllBytes(RulesFile.Path, _earlier);
    }

    private AgentRulesFile RulesFile => AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, _path));

    private string KeptPath => RulesFile.EarlierPath(AgentRulesUpgrade.SecondFormat);

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>What 1.1.2 answered is answered alike before and after the file is written, the file it left is kept, and a second start writes nothing.</summary>
    [Fact]
    public void The_112_releases_rules_are_written_once_and_answer_as_they_did()
    {
        AnswersAsBefore(Read());

        Assert.True(Upgrade(out var from));

        Assert.Equal(AgentRulesUpgrade.SecondFormat, from);
        AnswersAsBefore(Read());
        Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
        Assert.Contains("\nformat = 3\n", File.ReadAllText(RulesFile.Path), StringComparison.Ordinal);
        var (file, vault) = (File.ReadAllBytes(RulesFile.Path), File.ReadAllBytes(_path));

        Assert.False(Upgrade(out _));
        Reopen();
        Assert.False(Upgrade(out _));

        AnswersAsBefore(Read());
        Assert.Equal(file, File.ReadAllBytes(RulesFile.Path));
        Assert.Equal(vault, File.ReadAllBytes(_path));
    }

    /// <summary>The first original stays, alongside the last three distinct files upgraded at the same path.</summary>
    [Fact]
    public void Each_distinct_112_original_is_kept_without_replacing_the_first()
    {
        var vault = File.ReadAllBytes(_path);
        Assert.True(Upgrade(out _));

        foreach (var number in new[] { 1, 2, 3, 4, 3 })
        {
            _vault.Dispose();
            File.WriteAllBytes(_path, vault);
            File.WriteAllText(RulesFile.Path, $"# original {number}\n" + System.Text.Encoding.UTF8.GetString(_earlier));
            Reopen();
            Assert.True(Upgrade(out _));
        }

        Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
        var others = Directory.GetFiles(Path.GetDirectoryName(KeptPath)!).Where(path => path != KeptPath);
        Assert.Equal(["# original 2", "# original 3", "# original 4"], others.Select(path => File.ReadLines(path).First()).Order(StringComparer.Ordinal));
    }

    /// <summary>The first unlock writes the rules and says so on one line of the log, and the next finds nothing to do.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_unlock_writes_them_once_and_says_so(bool stoppedAfterCount)
    {
        if (stoppedAfterCount)
        {
            Assert.Throws<InvalidOperationException>(() => Rules(edit =>
            {
                Saved(edit);
                throw new InvalidOperationException("stopped");
            }).TryRewriteEarlierForm(() => true, () => [], out _, out _));
            Reopen();
            _rules.PendingReset();
            AnswersAsBefore(Read());
            Assert.False(_rules.TryRewriteEarlierForm(() => false, () => [], out _, out _));
        }

        var counted = File.ReadAllBytes(_path);
        using OwnerLog log = new(_directory);
        using SessionLifetime lifetime = new();

        for (var unlock = 0; unlock < 2; unlock++)
        {
            using var server = SessionServer.Build(new SessionServerOptions
            {
                Vault = VaultIdentity.Of(_directory, _path),
                Lifetime = lifetime,
                CurrentLifetime = () => lifetime,
                UnlockedFor = _ => _vault,
                Channel = new FakeChannel(),
                Rules = _rules,
                Audit = () => log.Log,
            });
        }

        AnswersAsBefore(Read());
        Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
        var line = Assert.Single(log.Lines(), line => line.GetProperty("method").GetString() == "rules-changed");
        Assert.Equal(SessionServer.RewroteSecondFormReason, line.GetProperty("reason").GetString());
        if (stoppedAfterCount)
        {
            Assert.Equal(counted, File.ReadAllBytes(_path));
        }
    }

    /// <summary>Real requests after the unlock that converts the settings: a command 1.1.2 allowed runs once the person says it is their tool, and its Never and a read give nothing.</summary>
    [Fact]
    public async Task Requests_after_the_unlock_go_by_the_converted_settings()
    {
        using OwnerLog log = new(_directory);
        using SessionLifetime lifetime = new();
        AgentRuns runs = new(_ => true);
        _rules = new SealedAgentRules(RulesFile, () => _vault, lifetime.RulesWrite, Saved, runs: runs);
        FakeChannel channel = new() { Answer = ApprovalAnswer.ApprovedOnce, Theirs = ToolAnswer.Yes };
        using var server = SessionServer.Build(new SessionServerOptions
        {
            Vault = VaultIdentity.Of(_directory, _path),
            Lifetime = lifetime,
            CurrentLifetime = () => lifetime,
            UnlockedFor = _ => _vault,
            Channel = channel,
            Rules = _rules,
            Runs = runs,
            Audit = () => log.Log,
        });

        // The rules were sealed at another path, so no yes holds until the vault is said to be that one; and with logins off, the Never on one is never reached.
        Assert.True(_rules.TryChange(rules => rules with { Sentences = new AgentScopePage(Here(rules), Who.Agent("claude-code"), VaultContents.Read(_vault)).Turn(ScopeKind.Logins, true)(Here(rules)) }, out var problem), problem);

        InputPeer run = new(4001, 17, null);
        PipeCaller.Current = new AuditCaller(900, "/usr/local/bin/keypaste", null, null) { Asker = new AuditCaller(run.Pid, "/opt/tool", CallerSignature.Valid, "Q6L2SF6YDW") };
        PipeCaller.CurrentRun = run;
        var token = TestContext.Current.CancellationToken;
        var session = (await server.Authority.AttachAsync(new AttachRequest(_path) { Client = new AttachClient("Claude Code", "2.1.0", "claude-code") }, "conn-1", token)).Session!;
        RunRequest command = new()
        {
            Program = OperatingSystem.IsWindows() ? @"C:\tools\npm.exe" : "/usr/bin/npm",
            Command = ["npm", "test"],
            Directory = _directory,
            Reason = "test",
            Exposure = ["**"],
            ClientLabel = "claude-code",
            Vault = _path,
            Session = session,
        };

        var allowed = await server.Authority.ReleaseRunAsync(command with { Project = "shop" }, "conn-1", token);
        Assert.Equal(["API_KEY", "STRIPE_KEY"], allowed.Set.Variables.Select(variable => variable.Key).Order(StringComparer.Ordinal));
        Assert.Null(allowed.Release!.Start());
        Assert.Equal(("run", "granted", "allowed", "38a5b0e0d509941a"), Logged());

        var never = await server.Authority.ReleaseRunAsync(command with { References = [new RunReference("PASSWORD", "kp:///work/GitHub#password")] }, "conn-1", token);
        Assert.Empty(never.Set.Variables);
        Assert.Equal(("run", "denied", "blocked", "982c08115d40e4a3"), Logged());

        var read = await server.Authority.RequestAsync(
            new CredentialRequest { Entry = "env/shop/dev/STRIPE_KEY", Field = "STRIPE_KEY", Reason = "test", Exposure = ["**"], ClientLabel = "claude-code", Vault = _path, Session = session }, "conn-1", token);
        Assert.Null(read.Value);
        Assert.Equal(("request_credential", "denied", "blocked", "default"), Logged());

        Assert.Single(channel.ToolQuestions);
        Assert.Empty(channel.Questions);

        (string?, string?, string?, string?) Logged() => log.Lines()[^1] is var line
            ? (line.GetProperty("tool").GetString(), line.GetProperty("decision").GetString(), line.GetProperty("method").GetString(), DecidedBy(line.GetProperty("decided")))
            : default;

        static string? DecidedBy(JsonElement decided) => (decided.TryGetProperty("rule", out var id) ? id : decided.GetProperty("by")).GetString();
    }

    /// <summary>If the counted file can't take its place yet, the conversion must not be reported both now and when it can.</summary>
    [Fact]
    public void A_conversion_that_cannot_take_its_place_is_reported_once()
    {
        var path = RulesFile.Path;
        var stopped = Rules(edit =>
        {
            var saved = Saved(edit);
            File.Move(path, path + ".away");
            Directory.CreateDirectory(path);
            return saved;
        });
        var reported = stopped.TryRewriteEarlierForm(() => true, () => [], out _, out _);
        Assert.True(File.Exists(path + ".next"));
        Directory.Delete(path);
        File.Move(path + ".away", path);

        Reopen();
        Assert.NotEqual(reported, Upgrade(out _));
        Assert.False(Upgrade(out _));
        Assert.False(File.Exists(path + ".next"));
        AnswersAsBefore(Read());
    }

    /// <summary>Who is connected, by which ID, what each sees, how many values it may ask for, and the types known are carried over, and none reads values; nobody is confirmed, and the agent disconnected elsewhere stays so.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Everything_but_a_yes_is_carried_over_as_it_was(bool isWritten)
    {
        if (isWritten)
        {
            Assert.True(Upgrade(out _));
        }

        var held = Read();

        Assert.Equal(
            [
                new KnownAgent("claude-code") { Connection = "768741845d5791f248cff622744bf443" },
                new KnownAgent("codex") { Connection = "0b53304f26b7f73fafcfcfc7a16b14f5" },
                new KnownAgent("cursor") { Connection = "2e0e66768b6979562a1ec98f526b0ad2" },
            ],
            held.Agents);
        Assert.Equal(
            [("codex", Sight.Unlisted, null), ("codex", Sight.Shown, "work/**"), (null, Sight.Never, null)],
            held.Sentences.Seen.Where(seen => !seen.IsDefault).Select(seen => (seen.Who.Name, seen.Sight, seen.Place.Pattern)));
        Assert.Equal((1, 3, 3), (held.Sentences.MostTogether(Who.Agent("codex")), held.Sentences.MostTogether(Who.Agent("cursor")), held.Sentences.MostTogether(Who.AllAgents)));
        Assert.False(LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _path), held.Sentences).Reads(Who.Agent("claude-code")).IsOn);
        Assert.Equal(5, held.Records.Count);
        Assert.Equal(new DateTimeOffset(2027, 7, 1, 12, 0, 0, TimeSpan.Zero), Assert.Single(held.Sentences.Access, sentence => sentence.Id == "a1926925b6a460de").End?.Time);
        Assert.DoesNotContain(held.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow && (sentence.Actions & (AccessActions.WebRequests | AccessActions.Make | AccessActions.Replace)) != 0);
    }

    /// <summary>1.1.2's file put back once this keypaste wrote its own is not followed, and its kept copy outlasts every start.</summary>
    [Fact]
    public void The_112_releases_file_put_back_is_not_followed()
    {
        Assert.True(Upgrade(out _));

        for (var time = 0; time < 5; time++)
        {
            File.WriteAllBytes(RulesFile.Path, _earlier);
            Assert.False(Upgrade(out _));
            Assert.DoesNotContain(Read(SealedAgentRules.IgnoredText).Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);
            Assert.Equal(_earlier, File.ReadAllBytes(RulesFile.Path));
            Assert.True(_rules.TryStartOver(SealedAgentRules.IgnoredText, out var problem), problem);
        }

        Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
    }

    /// <summary>A stop at any step leaves the rules read as they were, and the next start writes them.</summary>
    [Theory]
    [InlineData(Stopped.Kept)]
    [InlineData(Stopped.Next)]
    [InlineData(Stopped.Counted)]
    public void A_stop_at_any_step_leaves_the_same_answers(Stopped stop)
    {
        if (stop == Stopped.Kept)
        {
            // What is left of a start that stopped once it had copied the file.
            Directory.CreateDirectory(Path.GetDirectoryName(KeptPath)!);
            File.WriteAllBytes(KeptPath, _earlier);
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => Rules(edit =>
            {
                if (stop == Stopped.Counted)
                {
                    Saved(edit);
                }

                throw new InvalidOperationException("stopped");
            }).TryRewriteEarlierForm(() => true, () => [], out _, out _));
            Assert.True(File.Exists(RulesFile.Path + ".next"));
            Assert.Equal(_earlier, File.ReadAllBytes(RulesFile.Path));
        }

        Reopen();
        AnswersAsBefore(Read());
        var before = File.ReadAllBytes(_path);
        Assert.True(Upgrade(out var from));
        Assert.Equal(AgentRulesUpgrade.SecondFormat, from);
        Assert.Equal(stop == Stopped.Counted, before.SequenceEqual(File.ReadAllBytes(_path)));
        Assert.False(Upgrade(out _));

        AnswersAsBefore(Read());
        Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
        Assert.False(File.Exists(RulesFile.Path + ".next"));
        Assert.Contains("\nformat = 3\n", File.ReadAllText(RulesFile.Path), StringComparison.Ordinal);
    }

    /// <summary>A change 1.1.2 stopped at, counted by the vault and beside a file it replaces, is finished and then written in this form.</summary>
    [Fact]
    public void A_change_the_112_release_left_beside_the_file_is_taken_first()
    {
        File.Move(RulesFile.Path, RulesFile.Path + ".next");

        AnswersAsBefore(Read());
        Assert.True(Upgrade(out _));

        AnswersAsBefore(Read());
        Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
    }

    /// <summary>Without the home's identity the only counted file can be the one beside the missing file.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unreadable_home_identity_leaves_the_counted_rules_alone(bool isPending)
    {
        var home = RulesFile.HomeIdPath;
        var next = RulesFile.Path + ".next";
        if (isPending)
        {
            File.Move(RulesFile.Path, next);
        }
        else
        {
            File.Delete(RulesFile.Path);
        }

        File.Move(home, home + ".away");
        Directory.CreateDirectory(home);
        _rules.PendingReset();
        if (isPending)
        {
            Assert.Equal(_earlier, File.ReadAllBytes(next));
        }

        Assert.False(_rules.TryRead(out _, out var problem));
        Assert.Contains("agents.id", problem, StringComparison.Ordinal);
        Assert.False(_rules.TryChange(rules => rules, out _));
        Assert.False(_rules.TryStartOver(null, out _));
        Assert.False(Upgrade(out _));
        Directory.Delete(home);
        File.Move(home + ".away", home);

        if (isPending)
        {
            AnswersAsBefore(Read());
            Assert.True(Upgrade(out _));
            Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
        }
        else
        {
            Read(SealedAgentRules.MissingText);
        }
    }

    /// <summary>A missing or broken identity cannot establish that a waiting change was never counted.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Waiting_rules_need_their_home_identity(bool damaged)
    {
        var home = RulesFile.HomeIdPath;
        File.Move(RulesFile.Path, RulesFile.Path + ".next");
        File.Move(home, home + ".away");
        if (damaged)
        {
            File.WriteAllText(home, "broken");
            Assert.False(RulesFile.TryEnsureHomeId(out _, out _));
            Assert.Equal("broken", File.ReadAllText(home));
        }

        Assert.False(_rules.TryRead(out _, out var problem));
        Assert.Contains("agents.id", problem, StringComparison.Ordinal);
        Assert.Equal(_earlier, File.ReadAllBytes(RulesFile.Path + ".next"));
        Assert.True(_rules.TryStartOver(null, out problem), problem);
        Assert.NotNull(RulesFile.HomeId());
        Assert.NotEqual(File.ReadAllText(home + ".away").Trim(), RulesFile.HomeId());
        Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
        var held = Read();
        Assert.Contains(held.Sentences.Access, sentence => !sentence.IsDefault && sentence.Answer == AccessRule.Block);
        Assert.DoesNotContain(held.Sentences.Access, sentence => !sentence.IsDefault && sentence.Answer == AccessRule.Allow);
    }

    /// <summary>Nothing is written where the earlier file can't be kept or the vault can't be saved, and what it says holds all the same.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_can_not_be_written_is_followed_as_it_is(bool isKept)
    {
        if (!isKept)
        {
            Directory.CreateDirectory(KeptPath);
        }

        var before = File.ReadAllBytes(_path);
        _rules = Rules(_ => new AgentSave(AgentSaveOutcome.Refused, "the vault holds other unsaved changes"));

        Assert.False(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem));

        Assert.Contains(isKept ? "unsaved changes" : "could not be kept", problem, StringComparison.Ordinal);
        AnswersAsBefore(Read());
        Assert.Equal(_earlier, File.ReadAllBytes(RulesFile.Path));
        Assert.False(File.Exists(RulesFile.Path + ".next"));
        Assert.Equal(before, File.ReadAllBytes(_path));
    }

    /// <summary>In a read-only vault the rules hold in this form without a write.</summary>
    [Fact]
    public void In_a_read_only_vault_the_rules_hold_unwritten()
    {
        using var mark = ReadOnlyMark.Put(ReadOnlyMark.File, _path);

        Assert.False(Upgrade(out _));

        AnswersAsBefore(Read());
        Assert.Equal(_earlier, File.ReadAllBytes(RulesFile.Path));
        Assert.False(File.Exists(KeptPath));
    }

    /// <summary>
    /// While nobody can say which agents are connected here, none is, the file is left in the form it has, and what is set meanwhile takes
    /// nothing of theirs away: with their IDs back every answer is as it was. The one that was disconnected stays so.
    /// </summary>
    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData("{", false)]
    [InlineData("{", true)]
    [InlineData("{}", false)]
    [InlineData("{}", true)]
    public void With_the_agents_ids_lost_for_a_while_nothing_of_theirs_is(string? left, bool isSetMeanwhile)
    {
        var connections = Path.Combine(_directory, "agent-connections.json");
        var ids = File.ReadAllBytes(connections);
        var held = Read();
        var vault = File.ReadAllBytes(_path);
        File.Delete(connections);

        if (left is not null)
        {
            File.WriteAllText(connections, left);
        }

        Assert.False(Upgrade(out _));
        Assert.Equal(_earlier, File.ReadAllBytes(RulesFile.Path));
        Assert.Equal(vault, File.ReadAllBytes(_path));
        var lost = Read();
        Assert.Empty(lost.Agents);
        Assert.DoesNotContain(lost.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);

        if (isSetMeanwhile)
        {
            Assert.True(_rules.TryChange(rules => rules.Saying(AccessActions.DeleteForever, AccessRule.Block, agent: "a-tool"), out var problem), problem);
            Assert.Empty(Read().Agents);
            Assert.Equal(left, File.Exists(connections) ? File.ReadAllText(connections) : null);
        }

        File.WriteAllBytes(connections, ids);
        Reopen();
        Assert.Equal(!isSetMeanwhile, Upgrade(out _));

        AnswersAsBefore(Read());
        Assert.Equal(held.Agents.OrderBy(agent => agent.Name, StringComparer.Ordinal), Read().Agents.OrderBy(agent => agent.Name, StringComparer.Ordinal));
        Assert.Equal(IdsOf(held).Order(StringComparer.Ordinal), IdsOf(Read()).Order(StringComparer.Ordinal));

        static IEnumerable<string> IdsOf(AgentRules rules) => rules.Sentences.Access.Where(sentence => sentence.Who.Name != "a-tool").Cast<AccessStatement>().Concat(rules.Sentences.Seen).Select(sentence => sentence.Id)
            .Concat(rules.Sentences.Together.Select(sentence => sentence.Id));
    }

    /// <summary>A file that was changed by hand or can't be read is neither followed nor written over.</summary>
    [Theory]
    [InlineData("answer = \"block\"", "answer = \"allow\"", true)]
    [InlineData("name = \"cursor\"\n", "name = \"cursor\"\nconfirmed = \"yes\"\n", false)]
    [InlineData("name = \"cursor\"\n", "name = \"cursor\"\nmaker = \"anysphere\"\n", false)]
    [InlineData("[[seal]]", "[[seal", false)]
    public void A_damaged_file_is_left_as_it_is(string from, string to, bool isRead)
    {
        var damaged = File.ReadAllText(RulesFile.Path).Replace(from, to, StringComparison.Ordinal);
        File.WriteAllText(RulesFile.Path, damaged);

        Assert.False(Upgrade(out _));

        Assert.Equal(isRead, _rules.TryRead(out var held, out _));
        Assert.DoesNotContain(held?.Sentences.Access ?? [], sentence => sentence.Answer == AccessRule.Allow);
        Assert.Equal(damaged, File.ReadAllText(RulesFile.Path));
        Assert.False(File.Exists(KeptPath));
    }

    /// <summary>A vault moved or copied before the upgrade keeps what its earlier file refuses, and all of it, in this form, once the person says it moved.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_vault_at_a_new_path_takes_its_earlier_rules_in_this_form(bool isMoved)
    {
        var earlier = KeptPath;
        _vault.Dispose();
        var second = Path.Combine(_directory, "elsewhere.kdbx");
        File.Copy(_path, second);
        _path = second;
        Reopen();

        var before = Read(SealedAgentRules.MayBeCopyText).Sentences.Access.Where(sentence => !sentence.IsDefault).ToList();
        Assert.All(before, sentence => Assert.Equal(AccessRule.Block, sentence.Answer));
        Assert.Equal(["982c08115d40e4a3", "a479ee95f02eca10", "f6043be57c31aa7f"], before.Select(sentence => sentence.Id).Order(StringComparer.Ordinal));
        Assert.True(isMoved ? _rules.TryMove(out var problem) : _rules.TryStartOver(SealedAgentRules.MayBeCopyText, out problem), problem);

        var held = Read();
        Assert.Equal(["claude-code", "codex", "cursor"], held.Agents.Select(agent => agent.Name));
        Assert.All(held.Agents, agent => Assert.False(agent.IsConfirmed));
        Assert.Equal(isMoved, held.Sentences.Access.Any(sentence => sentence is { Answer: AccessRule.Allow, Actions: AccessActions.Commands }));
        Assert.Contains("\nformat = 3\n", File.ReadAllText(RulesFile.Path), StringComparison.Ordinal);
        Assert.Equal(_earlier, File.ReadAllBytes(earlier));
    }

    /// <summary>A file still naming the vault's first path gives the same answer on each confirmed move.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_move_keeps_the_vault_a_command_was_allowed_for(bool writtenFirst)
    {
        var known = Assert.Single(Read().Sentences.Vaults);
        Assert.NotEqual(RulesFile.VaultKey, known.Key);
        if (writtenFirst)
        {
            Assert.True(Upgrade(out _));
        }

        var first = _path;
        foreach (var name in new[] { "second.kdbx", "third.kdbx" })
        {
            _vault.Dispose();
            var there = Path.Combine(_directory, name);
            File.Copy(_path, there);
            _path = there;
            Reopen();

            Read(SealedAgentRules.MayBeCopyText);
            Assert.True(_rules.TryMove(out var problem), problem);
            Reopen();
            var writing = new RulesWrite();
            _rules = new SealedAgentRules(RulesFile, () => _vault, writing, Saved);
            var linked = LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _path), Read().Sentences);
            var item = _vault.EntryUuid(new EntryName("env/shop/dev", "API_KEY"))!;
            var request = linked.Request(Who.Agent("claude-code"), AccessActions.Commands, item, RequestSubject.OfField("API_KEY"), new RuledType(FieldType.Secret));
            Assert.Equal(AccessRule.Allow, request!.Decide(_now).Answer);
            Assert.Equal(known.Id, linked.Vault);
            Assert.Equal(known.Id, writing.IdForLine(RulesFile.VaultKey));
        }

        Assert.True(_rules.TryChange(rules => rules.Saying(FieldType.Note, AccessRule.Block), out var why), why);
        _path = first;
        Reopen();
        Assert.Equal(AccessRule.Block, Read(SealedAgentRules.MayBeCopyText).Answers(FieldType.Note));
        Assert.True(_rules.TryStartOver(SealedAgentRules.MayBeCopyText, out why), why);
        Assert.NotEqual(known.Id, LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _path), Read().Sentences).Vault);
    }

    /// <summary>The only counted file at the earlier path can still be beside its place when the vault moves.</summary>
    [Fact]
    public void A_move_waits_until_the_counted_earlier_file_can_be_kept()
    {
        var kept = KeptPath;
        var next = RulesFile.Path + ".next";
        File.Move(RulesFile.Path, next);
        Directory.CreateDirectory(kept);
        _vault.Dispose();
        var there = Path.Combine(_directory, "moved.kdbx");
        File.Move(_path, there);
        _path = there;
        Reopen();

        var before = File.ReadAllBytes(_path);
        Assert.False(_rules.TryMove(out var problem));
        Assert.Contains("could not be kept", problem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_path));
        Assert.False(File.Exists(RulesFile.Path));
        Directory.Delete(kept);
        Assert.True(_rules.TryMove(out problem), problem);
        Assert.Equal(_earlier, File.ReadAllBytes(kept));
        Assert.Equal(_earlier, File.ReadAllBytes(next));
    }

    /// <summary>Starting over before the first conversion keeps the earlier file beyond the last three starts.</summary>
    [Fact]
    public void Starting_over_first_keeps_the_earlier_file()
    {
        var title = SealedAgentRules.CountTitle(RulesFile.HomeId()!);
        _vault.WriteRecord(new EntryName(ReservedGroups.Keys, title), AcafIds.Agent, SealedAgentRules.CountField, "damaged");
        _vault.Save();
        Read(SealedAgentRules.UncountedText);
        Assert.True(_rules.TryStartOver(SealedAgentRules.UncountedText, out var problem), problem);
        for (var time = 0; time < 4; time++)
        {
            File.WriteAllText(RulesFile.Path, "[[broken");
            Assert.True(_rules.TryStartOver(null, out problem), problem);
        }

        Assert.Equal(_earlier, File.ReadAllBytes(KeptPath));
    }

    /// <summary>The whole encoded file must fit, including its seal, and every section must read back before the vault counts it.</summary>
    [Theory]
    [InlineData((AgentRulesFile.MaximumBytes / (2 * 7800)) + 1, 7800, "KiB")]
    [InlineData(1, 8001, "written")]
    public void Unreadable_rules_are_never_counted(int settings, int length, string reason)
    {
        var before = File.ReadAllBytes(_path);
        Assert.False(_rules.TryChange(rules => WithPatterns(rules, settings, length), out var problem));
        Assert.Contains(reason, problem, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(_path));
        Assert.Equal(_earlier, File.ReadAllBytes(RulesFile.Path));
        Assert.False(File.Exists(RulesFile.Path + ".next"));
        AnswersAsBefore(Read());
    }

    /// <summary>A full file can give each connected agent its own copy of every shared refusal over an ask.</summary>
    [Fact]
    public void Every_setting_in_a_full_file_can_be_written_and_read_on_its_own()
    {
        var original = EarlierRules();
        var vault = Assert.Single(original.Sentences.Vaults).Id;
        var place = new AccessPlace { Vault = vault };
        var label = new string('例', AgentNames.MaximumLength - 2);
        var agents = Enumerable.Range(0, AgentRules.MaximumAgents).Select(at => new AccessSentence($"{at:x16}", Who.Agent($"{label}{at:x2}"), AccessActions.Read, place, null, AccessRule.Allow));
        var ask = new AccessSentence("ask", Who.AllAgents, AccessActions.Read, place with { Item = "186461124f493e44b4aa071c0d5c9aae" }, null, AccessRule.Ask);
        var count = 1024 - AccessSentences.Defaults.Count - AgentRules.MaximumAgents - 1;
        AgentRules WithNevers(int length, int extra = 0)
        {
            var path = new string('例', length);
            var first = path + new string('a', extra);
            var nevers = Enumerable.Range(0, count).Select(at => new AccessSentence($"{at + 1024:x16}", Who.AllAgents, AccessActions.Read,
                place with { Folder = $"{at:x32}", FolderName = $"{(at == 0 ? first : path)}/{at}" }, null, AccessRule.Block));
            return original with
            {
                Agents = [.. agents.Select(yes => new KnownAgent(yes.Who.Name!))],
                Sentences = AccessSentences.Defaults with
                {
                    Vaults = original.Sentences.Vaults,
                    Access = [.. AccessSentences.Defaults.Access, .. nevers, ask, .. agents],
                },
            };
        }

        const int bytes = 1024 * 1024;
        WriteEarlier(WithNevers(0));
        var available = bytes - (int)new FileInfo(RulesFile.Path).Length;
        WriteEarlier(WithNevers(available / (3 * count), available % (3 * count)));
        Assert.Equal(bytes, new FileInfo(RulesFile.Path).Length);
        Assert.True(RulesFile.TryRead(out var converted, out var problem), problem);
        var settings = count * (AgentRules.MaximumAgents + 1) + 1;
        Assert.Equal(settings, converted.Sentences.Access.Count(sentence => !sentence.IsDefault));

        AgentRulesFile file = new(Path.Combine(_directory, "converted.toml"), RulesFile.HomeIdPath);
        var timer = Stopwatch.StartNew();
        Assert.True(file.TryWrite(converted, null, out problem), problem);
        var write = timer.Elapsed;
        timer.Restart();
        Assert.True(file.TryRead(out var read, out problem), problem);
        timer.Stop();
        _output.WriteLine($"{settings} settings, {new FileInfo(file.Path).Length} bytes, write with read-back {write.TotalMilliseconds:F0} ms, read {timer.Elapsed.TotalMilliseconds:F0} ms");
        Assert.Equal(settings, File.ReadLines(file.Path).Count(line => line == "[[access]]"));
        Assert.Equal(settings, read.Sentences.Access.Count(sentence => !sentence.IsDefault));
    }

    [Fact]
    public void A_scope_and_each_wide_yes_list_their_own_projects_folders_and_items()
    {
        var rules = AgentRules.Defaults;
        var access = Here(rules);
        var who = Who.Agent("tool");
        SeenChoice choice = new(SeenKind.Picked, false, new HashSet<string> { "one", "two" },
            Enumerable.Range(0, 61).Select(at => $"{at:x32}").ToHashSet(), new HashSet<string> { "186461124f493e44b4aa071c0d5c9aae" });
        var seen = choice.Keep(access, who, [], sentences => Here(rules with { Sentences = sentences }));
        var place = new AccessPlace { Vault = access.Vault, InSight = true };
        var yes = new AccessSentence("first", who, AccessActions.Commands, place, null, AccessRule.Allow) { Kept = choice.Kept(access.Vault) };
        var written = rules with { Sentences = seen with { Access = [.. seen.Access, yes, yes with { Id = "second", Actions = AccessActions.Save }] } };

        Assert.True(RulesFile.TryWrite(written, null, out var problem), problem);
        var lines = File.ReadAllLines(RulesFile.Path);
        Assert.Single(lines, line => line == "[[sight]]");
        Assert.Equal(2, lines.Count(line => line == "[[access]]"));
        Assert.Equal(3, lines.Count(line => line == "projects = [\"one\", \"two\"]"));
        Assert.Equal(3, lines.Count(line => line.StartsWith("items = [", StringComparison.Ordinal)));
        Assert.Equal(9, lines.Count(line => line.StartsWith("folders = [", StringComparison.Ordinal)));
        Assert.True(RulesFile.TryRead(out var read, out problem), problem);
        Assert.True(choice.IsSame(SeenChoice.Of(Here(read), who)));
        Assert.All(read.Sentences.Access.Where(sentence => !sentence.IsDefault), sentence => Assert.Equal(yes.Kept.Places, sentence.Kept!.Places));
        var connected = read.Connecting("tool").With(new KnownAgent("tool") { Connection = "unrecorded" });
        var disconnected = Here(connected.Disconnecting("tool"));
        Assert.False(disconnected.HasOwnScope(who));
        Assert.True(SeenChoice.Of(disconnected, who).AllProjects);
        Assert.Empty(SeenChoice.Of(disconnected, who).Folders);

        var without = AgentConnections.In(_directory).Without(connected);
        var hidden = SeenChoice.Of(Here(without), who);
        Assert.False(hidden.AllProjects);
        Assert.Empty(hidden.Folders);
        Assert.Empty(SeenChoice.Of(Here(read with { Sentences = AccessSentences.OnlyRefusing([read.Sentences]) }), who).Items);
        Assert.NotNull(without.Untold);
        Assert.True(without.Untold.TryAddTo(without, without, out var restored, out problem), problem);
        Assert.Single(restored.Sentences.Seen, sentence => sentence.Who == who);
        Assert.True(choice.IsSame(SeenChoice.Of(Here(restored), who)));
    }

    /// <summary>Each wide yes needs the folder's ID and restriction. Repeating a long display path on every answer can overflow the converted file.</summary>
    [Fact]
    public void Wide_answers_keep_the_folder_and_its_restriction_by_id()
    {
        var rules = EarlierRules();
        var place = new AccessPlace { Vault = Assert.Single(rules.Sentences.Vaults).Id };
        var folder = VaultContents.Read(_vault).Folders[0];
        var who = Who.Agent("tool");
        var written = rules with
        {
            Sentences = rules.Sentences with
            {
                Seen = [.. AccessSentences.Defaults.Seen,
                    new SightSentence("none", Who.AllAgents, place, Sight.Unlisted),
                    new SightSentence("folder", Who.AllAgents, place with { Folder = folder.Id, FolderName = folder.Name }, Sight.Shown),
                    new SightSentence("agent", who, place with { Stages = StageKind.None }, Sight.Unlisted)],
                Access = [.. AccessSentences.Defaults.Access, new AccessSentence("yes", who, AccessActions.Commands, place with { InSight = true }, null, AccessRule.Allow)],
            },
        };

        WriteEarlier(written);
        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        Reopen();
        var linked = Here(Read());
        var scope = Assert.Single(linked.Sentences.Seen, sentence => sentence.Who == who);
        Assert.Equal(folder.Name, Assert.Single(scope.Shown).FolderName);
        var yes = Assert.Single(linked.Sentences.Access, sentence => sentence.Id == "yes");
        Assert.Equal(place with { Folder = folder.Id, Stages = StageKind.Any }, Assert.Single(yes.Kept!.Places));
        Assert.Contains($"folders_in_projects = [\"{folder.Id}\"]", File.ReadAllText(RulesFile.Path), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(120, 10, 0)]
    [InlineData(240, 26, 60)]
    public void Many_nevers_held_up_over_an_ask_can_be_upgraded_and_saved_again(int count, int tools, int length)
    {
        var original = EarlierRules();
        var vault = Assert.Single(original.Sentences.Vaults).Id;
        var place = new AccessPlace { Vault = vault };
        var nevers = Enumerable.Range(0, count).Select(at => new AccessSentence($"never{at}", Who.AllAgents, AccessActions.Read, place with { Project = $"project{at}" }, null, AccessRule.Block));
        var label = new string('例', length);
        var agents = Enumerable.Range(0, tools).Select(at => new AccessSentence($"agent{at}", Who.Agent($"{label}t{at}"), AccessActions.Read, place, null, AccessRule.Allow));
        WriteEarlier(original with
        {
            Sentences = original.Sentences with
            {
                Access = [.. original.Sentences.Access, .. nevers, new AccessSentence("ask", Who.AllAgents, AccessActions.Read, place with { Item = "186461124f493e44b4aa071c0d5c9aae" }, null, AccessRule.Ask), .. agents],
            },
        });

        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        Reopen();
        Assert.False(Upgrade(out _));
        var read = Read();
        Assert.All(agents, yes => Assert.Equal(count, read.Sentences.Access.Count(sentence => sentence.Who == yes.Who && sentence.Answer == AccessRule.Block && sentence.Place.Project is not null)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public void A_choice_of_folders_near_the_file_limit_is_still_writable_after_conversion(int agents)
    {
        var original = EarlierRules();
        var vault = Assert.Single(original.Sentences.Vaults).Id;
        var place = new AccessPlace { Vault = vault };
        var asking = Enumerable.Range(0, agents).Select(at => new SightSentence($"agent{at}", Who.Agent($"tool-{at}"), place with { Stages = StageKind.None }, Sight.Unlisted)).ToList();
        var agent = asking[0].Who;
        const int count = 72;
        // Leave room for the earlier header and seal and a small change.
        var available = (1024 * 1024) - 1024 - System.Text.Encoding.UTF8.GetByteCount(AgentRulesFile.Canonical(WithFolders(0)));
        WriteEarlier(WithFolders(available / (2 * count)));

        AgentRules WithFolders(int length)
        {
            var path = new string('é', length);
            var folders = Enumerable.Range(0, count).Select(at => new SightSentence($"folder{at}", Who.AllAgents, place with { Folder = $"{at:x32}", FolderName = $"{path}/{at}" }, Sight.Shown));
            return original with
            {
                Sentences = original.Sentences with
                {
                    Seen = [.. original.Sentences.Seen, new SightSentence("none", Who.AllAgents, place, Sight.Unlisted), .. folders, .. asking],
                },
            };
        }

        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        Reopen();
        Assert.False(Upgrade(out _));
        Assert.True(_rules.TryChange(rules => rules with { Sentences = rules.Sentences with { Together = [new TogetherSentence("limit", agent, 1)] } }, out problem), problem);
        var linked = Here(Read());
        var scope = new AgentScopePage(linked, agent, VaultContents.Read(_vault));
        Assert.All(asking, choice => Assert.Equal(count, new AgentScopePage(linked, choice.Who, VaultContents.Read(_vault)).Picks.Count));
        Assert.All(scope.Picks, pick => Assert.Equal(StageKind.Any, pick.Restriction?.Stages));
        Assert.Equal(1, linked.Sentences.MostTogether(agent));
    }

    [Fact]
    public void Removing_one_of_many_converted_folder_choices_still_fits()
    {
        var original = EarlierRules();
        var vault = Assert.Single(original.Sentences.Vaults).Id;
        var place = new AccessPlace { Vault = vault };
        var folders = Enumerable.Range(0, 530).Select(at => new SightSentence($"folder{at}", Who.AllAgents, place with { Folder = $"{at:x32}" }, Sight.Shown));
        var agent = Who.Agent("other");
        WriteEarlier(original with
        {
            Sentences = original.Sentences with
            {
                Seen = [.. original.Sentences.Seen, new SightSentence("none", Who.AllAgents, place, Sight.Unlisted), .. folders, new SightSentence("agent", agent, place with { Stages = StageKind.None }, Sight.Unlisted)],
            },
        });

        Assert.True(Upgrade(out _));
        var linked = Here(Read());
        var scope = new AgentScopePage(linked, agent, VaultContents.Read(_vault));
        Assert.Equal(530, scope.Picks.Count);
        var removed = scope.Remove(scope.Picks[0])(linked);
        Assert.True(_rules.TryChange(rules => rules with { Sentences = removed }, out var problem), problem);
        Reopen();
        Assert.False(Upgrade(out _));
        var current = Here(Read());
        Assert.Equal(529, new AgentScopePage(current, agent, VaultContents.Read(_vault)).Picks.Count);
        Assert.Equal(530, new AgentScopePage(current, Who.AllAgents, VaultContents.Read(_vault)).Picks.Count);
    }

    [Fact]
    public void An_ask_beside_a_yes_keeps_the_other_fields_of_the_item()
    {
        var original = EarlierRules();
        var place = new AccessPlace { Vault = Assert.Single(original.Sentences.Vaults).Id, Item = "186461124f493e44b4aa071c0d5c9aae", Field = RequestSubject.OfField("one") };
        var given = new AccessSentence("yes", Who.AllAgents, AccessActions.Commands | AccessActions.Make, place, null, AccessRule.Allow)
        {
            OtherFields = [RequestSubject.OfField("two")],
        };
        WriteEarlier(original with { Sentences = original.Sentences with { Access = [.. AccessSentences.Defaults.Access, given] } });

        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        Reopen();
        Assert.Equal(given.OtherFields, Assert.Single(Read().Sentences.Access, said => said.Place == place && said.Answer == AccessRule.Ask).OtherFields);
    }

    [Theory]
    [InlineData(540)]
    [InlineData(72)]
    public void A_yes_split_by_action_still_fits_at_the_earlier_limit(int count)
    {
        var original = EarlierRules();
        var vault = Assert.Single(original.Sentences.Vaults).Id;
        var available = (1024 * 1024) - 512 - System.Text.Encoding.UTF8.GetByteCount(AgentRulesFile.Canonical(WithFolders(0)));
        var written = WithFolders(available / (2 * count));
        WriteEarlier(written);

        AgentRules WithFolders(int length)
        {
            var path = new string('é', length);
            var given = Enumerable.Range(0, count).Select(at => new AccessSentence($"yes{at}", Who.AllAgents, AccessActions.Commands | AccessActions.Make,
                new AccessPlace { Vault = vault, Folder = $"{at:x32}", FolderName = $"{path}/{at}" }, null, AccessRule.Allow));
            return original with { Sentences = original.Sentences with { Access = [.. AccessSentences.Defaults.Access, .. given] } };
        }

        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        Reopen();
        Assert.False(Upgrade(out _));
        Assert.True(_rules.TryChange(rules => rules, out problem), problem);
        var read = Read().Sentences.Access;
        Assert.Equal(count, read.Count(sentence => !sentence.IsDefault && sentence.Answer == AccessRule.Ask && sentence.Actions == AccessActions.Make));
        Assert.Equal(count, read.Count(sentence => !sentence.IsDefault && sentence.Answer == AccessRule.Allow && sentence.Actions == AccessActions.Commands));
        Assert.All(written.Sentences.Access.Where(sentence => !sentence.IsDefault), yes => Assert.Contains(read, sentence => sentence.Place == yes.Place && sentence.Answer == AccessRule.Ask));
    }

    [Fact]
    public void A_wide_answer_keeps_each_choice_in_the_vault_where_it_was_made()
    {
        var first = new AccessPlace { Vault = "one", Project = "first" };
        var second = new AccessPlace { Vault = "two", Project = "second" };
        var yes = new AccessSentence("yes", Who.AllAgents, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Allow);
        WriteEarlier(AgentRules.Defaults with
        {
            Sentences = AccessSentences.Defaults with
            {
                Access = [.. AccessSentences.Defaults.Access, yes],
                Seen = [.. AccessSentences.Defaults.Seen, new SightSentence("first", Who.AllAgents, first, Sight.Shown),
                    new SightSentence("second", Who.AllAgents, second, Sight.Shown)],
            },
        });

        Assert.True(RulesFile.TryRead(out var read, out var problem), problem);
        Assert.Equal([first, second], Assert.Single(read.Sentences.Access, sentence => sentence.Id == yes.Id).Kept!.Places);
    }

    [Fact]
    public void Every_wide_answer_keeps_the_whole_scope_after_conversion()
    {
        var original = EarlierRules();
        var vault = Assert.Single(original.Sentences.Vaults).Id;
        var projects = Enumerable.Range(0, 300).Select(at => new SightSentence($"chosen{at}", Who.AllAgents, new AccessPlace { Vault = vault, Project = $"project{at}" }, Sight.Shown));
        var agents = Enumerable.Range(0, 50).Select(at => new AccessSentence($"agent{at}", Who.Agent($"tool-{at}"), AccessActions.Commands, new AccessPlace { Vault = vault, InSight = true }, null, AccessRule.Allow));
        WriteEarlier(original with
        {
            Sentences = original.Sentences with
            {
                Seen = [.. original.Sentences.Seen, new SightSentence("none", Who.AllAgents, new AccessPlace { Vault = vault }, Sight.Unlisted), .. projects],
                Access = [.. original.Sentences.Access, .. agents],
            },
        });

        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        Reopen();
        Assert.False(Upgrade(out _));
        var read = Read();
        Assert.Single(read.Sentences.Seen, sentence => sentence.Id == "none" && sentence.Shown.Count() == 300);
        Assert.All(agents, yes => Assert.Equal(300, read.Sentences.Access.Single(sentence => sentence.Id == yes.Id).Kept!.Places.Count));
    }

    [Fact]
    public void Many_projects_shared_by_agents_that_ask_each_time_can_be_upgraded_and_saved_again()
    {
        var original = EarlierRules();
        var vault = Assert.Single(original.Sentences.Vaults).Id;
        var projects = Enumerable.Range(0, 120).Select(at => new SightSentence($"chosen{at}", Who.AllAgents, new AccessPlace { Vault = vault, Project = $"project{at}" }, Sight.Shown));
        var agents = Enumerable.Range(0, 10).Select(at => new SightSentence($"agent{at}", Who.Agent($"tool-{at}"), new AccessPlace { Vault = vault, Stages = StageKind.None }, Sight.Unlisted));
        WriteEarlier(original with
        {
            Sentences = original.Sentences with
            {
                Seen = [.. original.Sentences.Seen, new SightSentence("none", Who.AllAgents, new AccessPlace { Vault = vault }, Sight.Unlisted), .. projects, .. agents],
            },
        });

        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        Reopen();
        Assert.False(Upgrade(out _));
        Assert.True(_rules.TryChange(rules => rules, out problem), problem);
        var linked = Here(Read());
        Assert.All(agents, agent => Assert.Equal(120, SeenChoice.Of(linked, agent.Who).Projects.Count));
    }

    /// <summary>Types seen on the way to a conversion or a person's change can fill the file, without displacing anything it already held.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Seen_types_that_do_not_fit_leave_unrecorded_fields_at_least_secret(bool converting)
    {
        var original = EarlierRules();
        WriteEarlier(WithPatterns(original, 66, 7800));
        Assert.False(Read().RecordsFull);

        var item = _vault.EntryUuid(new EntryName("env/shop/dev", "API_KEY"))!;
        for (var at = 0; at < AgentRules.MaximumRecords; at++)
        {
            _vault.Types.Effective(item, $"new{at}", FieldType.Secret);
        }

        _vault.Types.Effective(item, "key", FieldType.PrivateKey);
        if (converting)
        {
            Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);
        }
        else
        {
            Assert.True(_rules.TryChange(rules => rules.Confirming(new ConfirmedType(item, "new799", FieldType.Text)), out var problem), problem);
        }

        Assert.False(SealedAgentRules.HoldsSeenTypes(_vault));
        Reopen();
        var held = Read();
        Assert.True(held.RecordsFull);
        Assert.Equal(FieldType.PrivateKey, held.ConfirmedFor(item, "key"));
        Assert.Equal(FieldType.Secret, held.ConfirmedFor(item, "unknown"));
        Assert.Equal(converting ? FieldType.Secret : FieldType.Text, held.ConfirmedFor(item, "new799"));
        Assert.All(original.Records, pair => Assert.Equal(pair.Value, held.Records[pair.Key]));
        Assert.Equal(original.Sentences.Seen.Count + 66, held.Sentences.Seen.Count);
    }

    private AgentRules EarlierRules()
    {
        var read = Read();
        return read with { Sentences = read.Sentences with { Access = [.. read.Sentences.Access.Select(said => said with { Kept = null })] } };
    }

    /// <summary>What the 1.1.2 release left off because nobody touched it, or never said anything of, is asked about once after the upgrade.</summary>
    [Fact]
    public void A_switch_nobody_touched_is_still_unanswered_after_the_upgrade()
    {
        WriteEarlier(AgentRules.Defaults with { Agents = [new KnownAgent("claude-code")], Sentences = AccessSentences.Defaults });
        Assert.True(Upgrade(out _));

        var linked = LinkedAccess.Read(_vault, VaultIdentity.Of(_directory, _path), Read().Sentences);
        Assert.Equal([ScopeKind.Logins, ScopeKind.Notes, ScopeKind.Cards, ScopeKind.Others, ScopeKind.PrivateKeys, ScopeKind.ReadValues], linked.OffUnanswered(Who.Agent("claude-code")));
    }

    private void WriteEarlier(AgentRules original)
    {
        var home = RulesFile.HomeId();
        var title = SealedAgentRules.CountTitle(home!);
        var count = _vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.CountField).Single(record => record.Title == title).Value;
        var earlier = AgentRulesFile.Canonical(original).Replace("format = 3", "format = 2", StringComparison.Ordinal);
        var covered = System.Text.Encoding.UTF8.GetBytes($"keypaste agents.toml 2\n{home}\n{count}\n{earlier}");
        var seal = Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(SealedAgentRules.KeyOf(_vault)!, covered));
        File.WriteAllText(RulesFile.Path, $"{earlier}\n[[seal]]\nmac = \"{seal}\"\n");
        SealedAgentRulesWriteTests.WithoutKeptSeal(_vault, RulesFile);
    }

    private static AgentRules WithPatterns(AgentRules rules, int count, int length)
    {
        var pattern = new string('é', length);
        var more = Enumerable.Range(0, count).Select(at => new SightSentence($"extra{at}", Who.AllAgents, new AccessPlace { Pattern = pattern }, Sight.Never));
        return rules with { Sentences = rules.Sentences with { Seen = [.. rules.Sentences.Seen, .. more] } };
    }

    /// <summary>A move said while the agents' IDs are lost takes along what they had, which holds once the IDs are back.</summary>
    [Fact]
    public void A_move_while_the_ids_are_lost_takes_along_what_the_agents_had()
    {
        _vault.Dispose();
        var second = Path.Combine(_directory, "elsewhere.kdbx");
        File.Copy(_path, second);
        _path = second;
        Reopen();
        var connections = Path.Combine(_directory, "agent-connections.json");
        var ids = File.ReadAllBytes(connections);
        File.Delete(connections);

        Assert.True(_rules.TryMove(out var problem), problem);
        Assert.Empty(Read().Agents);

        File.WriteAllBytes(connections, ids);
        Assert.Equal(["claude-code", "codex", "cursor"], Read().Agents.Select(agent => agent.Name));
        Assert.Contains(Read().Sentences.Access, sentence => sentence is { Answer: AccessRule.Allow, Who.Name: "claude-code" });
    }

    /// <summary>Another home that shares the vault is not touched, and its own earlier rules are written on their own.</summary>
    [Fact]
    public void Another_home_of_the_vault_goes_its_own_way()
    {
        var there = AgentRulesFile.For(Path.Combine(_directory, "other"), VaultIdentity.Of(_directory, _path));
        SealedAgentRules theirs = new(there, () => _vault, new RulesWrite(), Saved);
        Assert.True(theirs.TryChange(rules => rules.Connecting("codex").Saying(FieldType.Note, AccessRule.Block), out var problem), problem);
        var kept = File.ReadAllBytes(there.Path);

        Assert.True(Upgrade(out _));

        Assert.Equal(kept, File.ReadAllBytes(there.Path));
        Assert.True(theirs.TryRead(out var held, out problem), problem);
        Assert.Null(theirs.Ignored);
        Assert.Equal(AccessRule.Block, held.Answers(FieldType.Note));
        AnswersAsBefore(Read());
    }

    /// <summary>What is known of an agent comes back as it was written, under the seal, and one this keypaste doesn't know the maker of keeps it.</summary>
    [Fact]
    public void What_is_known_of_an_agent_comes_back()
    {
        Assert.True(Upgrade(out _));
        KnownAgent[] known =
        [
            new("claude-code") { Maker = "anthropic", Confirmed = AgentConfirmation.Yes },
            new("codex") { Confirmed = AgentConfirmation.Yes },
            new("cursor") { Maker = "a-later-maker", Confirmed = AgentConfirmation.Yes },
            new("gemini-cli") { IsAnyProgram = true },
        ];
        Assert.True(_rules.TryChange(rules => rules with { Agents = known }, out var problem), problem);

        Assert.Equal(known, TestRules.WithoutConnections(Read()).Agents);

        File.WriteAllText(RulesFile.Path, File.ReadAllText(RulesFile.Path).Replace("any_program = \"yes\"\n", "confirmed = \"yes\"\n", StringComparison.Ordinal));
        Assert.All(Read(SealedAgentRules.IgnoredText).Agents, agent => Assert.False(agent.IsConfirmed || agent.IsAnyProgram || agent.Maker is not null));
    }

    // The vault was sealed at another path, which its rules know it by.
    private LinkedAccess Here(AgentRules held)
    {
        var identity = VaultIdentity.Of(_directory, _path);
        var linked = LinkedAccess.Read(_vault, identity, held.Sentences);
        return linked.MayBe is [var known] ? LinkedAccess.Read(_vault, identity, linked.Moved(known.Id)) : linked;
    }

    /// <summary>Holds every answer against what 1.1.2 gave: the same, but that a yes for a web request asks and no value is read.</summary>
    private void AnswersAsBefore(AgentRules held)
    {
        var access = Here(held);
        var lines = File.ReadAllLines(Path.Combine(_written, "answers.tsv")).Skip(1).Select(line => line.Split('\t')).ToList();
        Assert.Equal(240, lines.Count);

        Assert.All(lines, cells =>
        {
            var name = new EntryName(cells[1][..cells[1].LastIndexOf('/')], cells[1][(cells[1].LastIndexOf('/') + 1)..]);
            var action = Enum.Parse<AccessActions>(cells[3]);
            var answer = access.Request(Who.Asking(cells[0]), action, _vault.EntryUuid(name)!, RequestSubject.OfField(cells[2]), new RuledType(FieldType.Secret))!.Decide(_now).Answer;
            Assert.Equal(action == AccessActions.Read ? "Block" : cells[4] == "Allow" && action == AccessActions.WebRequests ? "Ask" : cells[4], $"{answer}");
        });
    }

    private void Reopen()
    {
        _vault.Dispose();
        _vault = ClaimedVault.Open(_path, UpgradeFixture.Password);
        _rules = Rules();
    }

    private bool Upgrade(out int from) =>
        _rules.TryRewriteEarlierForm(() => true, () => throw new InvalidOperationException("the file says which agents are connected"), out from, out _);

    private AgentRules Read(string? ignored = null)
    {
        Assert.True(_rules.TryRead(out var rules, out var problem), problem);
        Assert.Equal(ignored, _rules.Ignored);
        return rules;
    }

    private SealedAgentRules Rules(Func<Func<Vault, bool>, AgentSave>? save = null) => new(RulesFile, () => _vault, new RulesWrite(), save ?? Saved);

    private AgentSave Saved(Func<Vault, bool> edit)
    {
        edit(_vault);
        _vault.Save();
        return AgentSave.Saved;
    }

    /// <summary>What was last kept on disk before the upgrade stopped.</summary>
    public enum Stopped
    {
        /// <summary>The copy of the earlier file.</summary>
        Kept = 0,

        /// <summary>The new file beside it.</summary>
        Next = 1,

        /// <summary>The vault that counts it.</summary>
        Counted = 2,
    }
}
