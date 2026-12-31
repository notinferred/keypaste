using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Ownership;
using Keypaste.Core.Upgrades;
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
    private string _path;
    private Vault _vault;
    private SealedAgentRules _rules;

    public AgentRulesUpgradeTests()
    {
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

    /// <summary>The first unlock writes the rules and says so on one line of the log, and the next finds nothing to do.</summary>
    [Fact]
    public void An_unlock_writes_them_once_and_says_so()
    {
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
    }

    /// <summary>Who is connected, by which ID, what each sees, how many values it may ask for, what it may suggest and the types known are carried over; nobody is confirmed, and the agent disconnected elsewhere stays so.</summary>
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
        Assert.Equal([SuggestWhen.Never], held.Sentences.Suggestions.Select(suggest => suggest.When));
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
        Assert.Equal(stop != Stopped.Counted, Upgrade(out _));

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

    /// <summary>Holds every answer against what 1.1.2 gave: the same, but that a yes for a web request asks.</summary>
    private void AnswersAsBefore(AgentRules held)
    {
        var identity = VaultIdentity.Of(_directory, _path);
        var linked = LinkedAccess.Read(_vault, identity, held.Sentences);

        // The vault was sealed at another path, which its rules know it by.
        var access = linked.MayBe is [var known] ? LinkedAccess.Read(_vault, identity, linked.Moved(known.Id)) : linked;
        var lines = File.ReadAllLines(Path.Combine(_written, "answers.tsv")).Skip(1).Select(line => line.Split('\t')).ToList();
        Assert.Equal(240, lines.Count);

        Assert.All(lines, cells =>
        {
            var name = new EntryName(cells[1][..cells[1].LastIndexOf('/')], cells[1][(cells[1].LastIndexOf('/') + 1)..]);
            var action = Enum.Parse<AccessActions>(cells[3]);
            var answer = access.Request(Who.Asking(cells[0]), action, _vault.EntryUuid(name)!, RequestSubject.OfField(cells[2]), new RuledType(FieldType.Secret))!.Decide(_now).Answer;
            Assert.Equal(cells[4] == "Allow" && action == AccessActions.WebRequests ? "Ask" : cells[4], $"{answer}");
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
