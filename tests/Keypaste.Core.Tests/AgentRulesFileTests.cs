using Keypaste.Core.Agents;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary><c>agents.toml</c>: what every agent gets on this computer, which an absent file leaves at the defaults and a file keypaste cannot read refuses.</summary>
[Trait("Level", "Integration")]
public sealed class AgentRulesFileTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-agent-rules-").FullName;

    private AgentRulesFile File => new(Path.Combine(_directory, "agents.toml"), Path.Combine(_directory, "agents.id"));

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void An_absent_file_holds_the_defaults_and_knows_no_agent()
    {
        Assert.True(File.TryRead(out var rules, out var problem), problem);

        Assert.Equal(AgentRules.Defaults, rules);
        Assert.Empty(rules.Agents);
        Assert.All([FieldType.Text, FieldType.Url, FieldType.Secret, FieldType.Note, FieldType.File], type => Assert.Equal(AccessRule.Block, rules.Answers(type)));
        rules = rules with { Sentences = rules.Sentences.Reading() };
        Assert.All([FieldType.Text, FieldType.Url, FieldType.Secret, FieldType.Note, FieldType.File], type => Assert.Equal(AccessRule.Ask, rules.Answers(type)));
        Assert.All([FieldType.PrivateKey, FieldType.Passkey], type => Assert.Equal(AccessRule.Block, rules.Answers(type)));
    }

    [Fact]
    public void What_is_written_reads_back_as_itself()
    {
        var written = (AgentRules.Defaults with { Sentences = AccessSentences.Defaults.Reading().Shown() })
            .Letting(FieldType.Secret)
            .Saying(FieldType.Note, AccessRule.Block)
            .Connecting("claude-code")
            .Connecting("cursor");

        var seal = new RulesSeal("0123abcd", 4_294_967_296);
        Assert.True(File.TryWrite(written, seal, out var problem), problem);
        Assert.True(File.TryReadFile(out var file, out problem), problem);
        var read = file.Rules;

        Assert.Equal(written, read);
        Assert.Equal((seal, true), (file.Seal, file.Present));
        Assert.Equal(["claude-code", "cursor"], read.Agents.Select(agent => agent.Name));
        Assert.Equal(AccessRule.Allow, read.Answers(FieldType.Secret));
    }

    /// <summary>
    /// The <c>[[fill]]</c> sections keypaste 1.0.0 wrote to remember the logins filled on each site, their sites encrypted or in the clear and as
    /// many as it kept, are read past, and the seal covers them as it wrote them.
    /// </summary>
    [Fact]
    public void An_earlier_keypastes_fill_sections_are_read_past_and_still_covered_by_the_seal()
    {
        var hidden = Convert.ToBase64String(new byte[12 + 448 + 16]);
        var written = "[[rules]]\nusername = \"shown\"\n\n[[agent]]\nname = \"claude-code\"\nrun = 1  # 1 lets it ask to run commands, each run asked\n"
            + "\n[[fill]]\npairing = \"work laptop\"\npaired = \"2026-11-16T10:00:00Z\"\nsite = \"" + hidden + "\"\nitem = \"0123456789abcdef0123456789abcdef\"\n"
            + string.Concat(Enumerable.Range(1, 127).Select(site =>
                $"\n[[fill]]\npairing = \"laptop\"\npaired = \"2026-11-16T10:00:00Z\"\norigin = \"https://site{site}.example:443\"\nitem = \"fedcba9876543210fedcba9876543210\"\n"));
        System.IO.File.WriteAllText(File.Path, written);

        Assert.True(File.TryReadFile(out var read, out var problem), problem);

        Assert.Equal(AgentRules.Defaults.Connecting("claude-code"), read.Rules);
        Assert.Equal(written, read.Covered);
        Assert.DoesNotContain("fill", AgentRulesFile.Canonical(read.Rules), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[[agent]]\nname = \"a\"\npassword = \"sometimes\"\n", "line 3")]
    [InlineData("[[agent]]\nname = \"a\"\npasskey = \"allow\"\n", "line 3")]
    [InlineData("[[always]]\nagent = \"a\"\nitem = \"0123\"\nfield = \"password\"\nrule = \"allow\"\n", "line 1")]
    [InlineData("[[always]]\nagent = \"a\"\nitem = \"0123456789abcdef0123456789abcdef\"\nfield = \"password\"\nrule = \"ask\"\n", "line 1")]
    [InlineData("[[pick]]\nagent = \"*\"\nname = \"Mail\"\nfield = \"password\"\nitem = \"0123456789abcdef0123456789abcdef\"\n", "line 1")]
    [InlineData("[[rules]]\npassword = \"sometimes\"\n", "line 2")]
    [InlineData("[[rules]]\npasskey = \"allow\"\n", "line 2")]
    [InlineData("[[rules]]\nhosts_and_references = \"allow\"\n", "line 2")]
    [InlineData("[[rules]]\nformat = 3\nrun = \"on\"\n", "line 3")]
    [InlineData("[[rules]]\nformat = 3\n\n[[agent]]\nname = \"a\"\nrun = \"on\"\n", "line 6")]
    [InlineData("[[rules]]\nformat = 3\n\n[[rule]]\ntype = \"secret\"\nrule = \"allow\"\n", "line 4")]
    [InlineData("[[rules]]\nformat = 3\n\n[[always]]\nagent = \"a\"\nitem = \"0123456789abcdef0123456789abcdef\"\nfield = \"password\"\nrule = \"block\"\n", "line 4")]
    [InlineData("[[client]]\nlabel = \"claude-code\"\n", "line 1")]
    [InlineData("[[agent]]\nname = \"claude-code\"\nrun = 2\n", "line 3")]
    [InlineData("[[agent]]\nname = \"claude-code\"\nrun = \"maybe\"\n", "line 3")]
    [InlineData("[[rules]]\nrun = \"yes\"\n", "line 2")]
    [InlineData("[[rules]]\nrun = \"on\"\n\n[[agent]]\nname = \"a\"\nrun = 0\n", "goes with no run in [[rules]]")]
    [InlineData("[[agent]]\nname = \"a\"\n[[agent]]\nname = \"a\"\n", "same agent")]
    [InlineData("[[fill]]\npairing = \"laptop\"\npaired = \"2026-11-16T10:00:00Z\"\nsite = \"AAAA\"\norigin = \"https://github.com:443\"\nitem = \"0123456789abcdef0123456789abcdef\"\n", "line 1")]
    public void A_file_keypaste_cannot_read_refuses_and_is_left_as_it_is(string text, string said)
    {
        var path = Path.Combine(_directory, "agents.toml");
        System.IO.File.WriteAllText(path, text);

        Assert.False(File.TryRead(out var rules, out var problem));
        Assert.Null(rules);
        Assert.Contains(said, problem, StringComparison.Ordinal);

        Assert.False(File.TryWrite(AgentRules.Defaults, seal: null, out _));
        Assert.Equal(text, System.IO.File.ReadAllText(path));
    }

    /// <summary>
    /// A file keypaste 1.0.0 wrote, each agent's run a number, reads as the same rules: 1 as the agent's own On, 0 as following every
    /// agent, whose run is off; the seal covers the text as 1.0.0 wrote it.
    /// </summary>
    [Fact]
    public void A_file_keypaste_100_wrote_reads_as_the_same_rules_and_is_covered_as_it_was_written()
    {
        const string categories = "password = \"ask\"\ncustom = \"ask\"\nvariable = \"ask\"\ncard = \"ask\"\nidentity = \"ask\"\ntotp = \"ask\"\nnotes = \"block\"\nattachment = \"ask\"\n";
        var written = "[[rules]]\nusername = \"hidden\"\n" + categories
            + "\n[[agent]]\nname = \"claude-code\"\nrun = 1  # 1 lets it ask to run commands, each run asked\n"
            + "\n[[agent]]\nname = \"cursor\"\nrun = 0  # 1 lets it ask to run commands, each run asked\npassword = \"block\"\n";
        System.IO.File.WriteAllText(File.Path, written);

        Assert.True(File.TryReadFile(out var read, out var problem), problem);

        Assert.Equal(written, read.Covered);
        Assert.Equal([new EarlierRun("claude-code", true), new EarlierRun("cursor", null)], read.Earlier!.Agents);
        Assert.Equal([new EarlierRule(null, EarlierCategory.Notes, AccessRule.Block), new EarlierRule("cursor", EarlierCategory.Password, AccessRule.Block)], read.Earlier.Rules.Where(rule => rule.Rule == AccessRule.Block));
        Assert.Equal(AgentRules.Defaults.Connecting("claude-code").Connecting("cursor"), read.Rules);
    }

    /// <summary>
    /// A file without its format version, as keypaste 1.0.2 wrote it, is covered as it was written, counts what it gave without asking, and leaves its
    /// agents alone to the rules: what it says becomes sentences once its seal holds.
    /// </summary>
    [Fact]
    public void A_file_keypaste_102_wrote_is_read_whole_and_counts_what_it_gave_without_asking()
    {
        const string allowed = "0123456789abcdef0123456789abcdef";
        const string blocked = "fedcba9876543210fedcba9876543210";
        var written = "[[rules]]\nusername = \"shown\"\nhosts_and_references = \"shown\"\nrun = \"on\"\npassword = \"allow\"\ncustom = \"ask\"\ncard = \"block\"\n"
            + "\n[[agent]]\nname = \"claude-code\"\nrun = \"off\"\nnotes = \"allow\"\n"
            + $"\n[[always]]\nagent = \"claude-code\"\nitem = \"{allowed}\"\nfield = \"password\"\nrule = \"allow\"\n"
            + $"\n[[always]]\nagent = \"claude-code\"\nitem = \"{blocked}\"\nfield = \"attachment:notes.txt\"\nrule = \"block\"\n"
            + $"\n[[pick]]\nagent = \"claude-code\"\nname = \"Mail\"\nfield = \"password\"\nitem = \"{allowed}\"\n";
        System.IO.File.WriteAllText(File.Path, written);

        Assert.True(File.TryReadFile(out var read, out var problem), problem);

        Assert.Equal(written, read.Covered);
        Assert.Equal(4, read.Earlier!.Reset);
        Assert.Equal([new EarlierRun("claude-code", false)], read.Earlier.Agents);
        Assert.Equal(new EarlierAnswer("claude-code", blocked, RequestSubject.OfAttachment("notes.txt"), AccessRule.Block), read.Earlier.Answers[1]);
        Assert.Equal(AgentRules.Defaults.Connecting("claude-code"), read.Rules);

        Assert.True(File.TryWrite(read.Rules, seal: null, out problem), problem);
        Assert.True(File.TryReadFile(out var again, out problem), problem);
        Assert.Null(again.Earlier);
        Assert.Equal(read.Rules, again.Rules);
    }

    [Fact]
    public void A_file_a_newer_keypaste_wrote_is_not_read()
    {
        System.IO.File.WriteAllText(File.Path, "[[rules]]\nformat = 4\n");

        Assert.False(File.TryRead(out _, out var problem));
        Assert.Contains("a newer keypaste wrote this file; update keypaste", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_home_has_one_random_identity_made_once()
    {
        Assert.Null(File.HomeId());
        Assert.True(File.TryEnsureHomeId(out var made, out var problem), problem);
        Assert.True(File.TryEnsureHomeId(out var again, out problem), problem);

        Assert.Equal(32, made.Length);
        Assert.Equal(made, again);
        Assert.Equal(made, File.HomeId());
    }

    /// <summary>A setting can be valid TOML and still be something the rules reader refuses.</summary>
    [Fact]
    public void A_setting_the_reader_refuses_is_not_written()
    {
        var rules = AgentRules.Defaults with { Agents = [new KnownAgent("cursor") { Maker = string.Empty }] };
        Assert.False(File.TryWrite(rules, seal: null, out var problem));
        Assert.Contains("maker", problem, StringComparison.Ordinal);
        Assert.False(System.IO.File.Exists(File.Path));
    }

    [Fact]
    public void Disconnecting_ends_what_an_agent_may_do_and_the_last_one_takes_what_all_agents_may_with_it()
    {
        AccessSentence Said(Who who, AccessRule answer) => new(AccessStatement.NewId(), who, AccessActions.Use, AccessPlace.Everywhere, null, answer);
        AccessSentence all = Said(Who.AllAgents, AccessRule.Allow), never = Said(Who.Agent("codex"), AccessRule.Block), other = Said(Who.Agent("cursor"), AccessRule.Allow);
        var rules = AgentRules.Defaults.Connecting("codex").Connecting("cursor") with
        {
            Sentences = AccessSentences.Defaults with { Access = [all, never, other, Said(Who.Agent("codex"), AccessRule.Allow)] },
        };

        var first = rules.Disconnecting("codex");
        Assert.Equal([all, never, other], first.Sentences.Access);
        Assert.Equal(["cursor"], first.Agents.Select(agent => agent.Name));
        Assert.Equal([never], first.Disconnecting("cursor").Sentences.Access);
    }

    /// <summary>A number that lets an agent ask for more than it would get without it ends with its connection, and one that holds it to fewer stays.</summary>
    [Fact]
    public void Disconnecting_ends_a_looser_number_of_values_at_once_and_keeps_a_stricter_one()
    {
        static AgentRules Rules(params (Who Who, int Most)[] said) => AgentRules.Defaults.Connecting("codex").Connecting("cursor") with
        {
            Sentences = AccessSentences.Defaults with { Together = [.. said.Select((each, at) => new TogetherSentence($"t{at}", each.Who, each.Most))] },
        };

        var (codex, cursor) = (Who.Agent("codex"), Who.Agent("cursor"));
        Assert.Equal(4, Rules((codex, 6)).Disconnecting("codex").Sentences.MostTogether(codex));
        Assert.Equal(2, Rules((codex, 2)).Disconnecting("codex").Sentences.MostTogether(codex));
        Assert.Equal(2, Rules((codex, 4), (Who.AllAgents, 2)).Disconnecting("codex").Sentences.MostTogether(codex));

        // One held to fewer than all agents keeps its own number, and no agent gets more by going and coming back.
        Assert.Equal(5, Rules((Who.AllAgents, 6), (codex, 5)).Disconnecting("codex").Connecting("codex").Sentences.MostTogether(codex));
        Assert.Equal(3, Rules((Who.AllAgents, 3), (codex, 6)).Disconnecting("codex").Sentences.MostTogether(codex));

        // All agents' number goes with the last agent, as what they may do without asking does.
        var first = Rules((Who.AllAgents, 6), (cursor, 5)).Disconnecting("codex");
        Assert.Equal((6, 5), (first.Sentences.MostTogether(codex), first.Sentences.MostTogether(cursor)));
        Assert.Empty(first.Disconnecting("cursor").Sentences.Together);
    }

    [Fact]
    public void Only_an_agents_name_is_connected() =>
        Assert.Throws<ArgumentException>(() => AgentRules.Defaults.Connecting("*"));
}
