using Keypaste.Core.Agents;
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
    public void An_absent_file_asks_about_every_value_shows_usernames_hides_hosts_and_references_and_runs_nothing()
    {
        Assert.True(File.TryRead(out var rules, out var problem), problem);

        Assert.False(rules.ShowsLinkedHosts);
        Assert.Empty(rules.Rules);
        Assert.All(RuledType.All, type => Assert.Equal(type.Default, rules.ForTarget(type).Rule));
        Assert.Equal(AccessRule.Allow, rules.ForTarget(new RuledType(FieldType.Text)).Rule);
        Assert.Equal(AccessRule.Ask, rules.ForTarget(new RuledType(FieldType.Secret)).Rule);
        Assert.Equal(AccessRule.Block, rules.ForTarget(new RuledType(FieldType.Passkey)).Rule);
        Assert.Equal(AccessRule.Block, rules.ForTarget(new RuledType(FieldType.OneTimeCode, SetupKey: true)).Rule);
        Assert.False(rules.Runs("claude-code"));
    }

    [Fact]
    public void What_is_written_reads_back_as_itself()
    {
        var written = (AgentRules.Defaults with { ShowsLinkedHosts = true })
            .Allowing(FieldType.Secret)
            .Ruling(FieldType.Note, AccessRule.Block)
            .WithRun("claude-code", run: true)
            .WithRun("cursor", run: false);

        Assert.True(File.TryWrite(written, "0123abcd", out var problem), problem);
        Assert.True(File.TryReadFile(out var file, out problem), problem);
        var read = file.Rules;

        Assert.Equal(written, read);
        Assert.Equal(("0123abcd", true), (file.Seal, file.Present));
        Assert.True(read.Runs("claude-code"));
        Assert.False(read.Runs("cursor"));
        Assert.True(read.ShowsLinkedHosts);
        Assert.Equal(AccessRule.Allow, read.ForTarget(new RuledType(FieldType.Secret)).Rule);
    }

    /// <summary>How long an Always allow lasts is never written to the file, which any program can write, so the file renders as keypaste 1.0.0's does.</summary>
    [Fact]
    public void How_long_an_Always_allow_lasts_is_never_written_to_the_file()
    {
        var written = AgentRules.Defaults with { AlwaysAllowLasts = AlwaysAllowLasts.UntilRemoved };

        Assert.True(File.TryWrite(written, null, out var problem), problem);
        Assert.True(File.TryRead(out var read, out problem), problem);

        Assert.Equal(AgentRulesFile.Canonical(AgentRules.Defaults), AgentRulesFile.Canonical(written));
        Assert.Equal(AlwaysAllowLasts.UntilLocked, read.AlwaysAllowLasts);
    }

    [Fact]
    public void An_agents_own_rules_and_remembered_answers_read_back_as_themselves()
    {
        const string item = "0123456789abcdef0123456789abcdef";
        var written = AgentRules.Defaults
            .Ruling(FieldType.Secret, AccessRule.Block, "claude-code")
            .Allowing(FieldType.Note, "claude-code")
            .Remembering(new RememberedAnswer("claude-code", item, "password", AccessRule.Allow), confirmed: true)
            .Remembering(new RememberedAnswer("cursor", item, RequestSubject.OfAttachment("deploy key.pem"), AccessRule.Block), confirmed: true)
            .Remembering(new RememberedPick("claude-code", "services/Mail", "password", item.ToUpperInvariant()), confirmed: true);

        Assert.True(File.TryWrite(written, seal: null, out var problem), problem);
        Assert.True(File.TryRead(out var read, out problem), problem);

        Assert.Equal(written, read);
        Assert.Equal(AgentRulesFile.Canonical(written), AgentRulesFile.Canonical(read));
        Assert.Equal(AccessRule.Block, read.RuleFor(new RuledType(FieldType.Secret), "claude-code"));
        Assert.Null(read.RuleFor(new RuledType(FieldType.Secret), "cursor"));
        Assert.Equal(item, read.PickFor("claude-code", "services/Mail", "password"));
        Assert.Null(read.PickFor("cursor", "services/Mail", "password"));
    }

    /// <summary>
    /// The <c>[[fill]]</c> sections an earlier keypaste wrote to remember the logins filled on each site, their sites encrypted or
    /// in the clear and as many as it kept, are read past: the rules come back without them, and the seal covers them as it wrote them.
    /// </summary>
    [Fact]
    public void An_earlier_keypastes_fill_sections_are_read_past_and_still_covered_by_the_seal()
    {
        var rules = AgentRules.Defaults.WithRun("claude-code", run: true);
        Assert.True(File.TryWrite(rules, seal: null, out var problem), problem);
        var hidden = Convert.ToBase64String(new byte[12 + 448 + 16]);
        var fills = "\n[[fill]]\npairing = \"work laptop\"\npaired = \"2026-11-16T10:00:00Z\"\nsite = \"" + hidden + "\"\nitem = \"0123456789abcdef0123456789abcdef\"\n"
            + string.Concat(Enumerable.Range(1, 127).Select(site =>
                $"\n[[fill]]\npairing = \"laptop\"\npaired = \"2026-11-16T10:00:00Z\"\norigin = \"https://site{site}.example:443\"\nitem = \"fedcba9876543210fedcba9876543210\"\n"));
        System.IO.File.AppendAllText(File.Path, fills);

        Assert.True(File.TryReadFile(out var read, out problem), problem);

        Assert.Equal(rules, read.Rules);
        Assert.Equal(AgentRulesFile.Canonical(rules) + fills, read.Covered);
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
    /// Every agent's run is written only while on, and an agent's own run only while it has one, so a file with neither renders as
    /// before the switch existed; an agent without its own follows Every agent's, and an unnamed bridge never runs.
    /// </summary>
    [Fact]
    public void Every_agents_run_and_each_agents_own_read_back_and_an_agent_without_its_own_follows_every_agent()
    {
        var written = (AgentRules.Defaults with { EveryAgentRuns = true })
            .WithRun("claude-code", run: null)
            .WithRun("cursor", run: false)
            .WithRun("codex", run: true);

        Assert.True(File.TryWrite(written, seal: null, out var problem), problem);
        Assert.True(File.TryRead(out var read, out problem), problem);
        var text = System.IO.File.ReadAllText(File.Path);

        Assert.Equal(written, read);
        Assert.Equal((true, false, true, true), (read.Runs("claude-code"), read.Runs("cursor"), read.Runs("codex"), read.Runs("gemini-cli")));
        Assert.Equal((null, false, true), (read.RunFor("claude-code"), read.RunFor("cursor"), read.RunFor("codex")));
        Assert.False(read.Runs(null));
        Assert.Contains("[[rules]]\nformat = 2\nrun = \"on\"\n", text, StringComparison.Ordinal);
        Assert.Contains("name = \"claude-code\"\n\n", text, StringComparison.Ordinal);
        Assert.Contains("name = \"cursor\"\nrun = \"off\"\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("run = \"", AgentRulesFile.Canonical(AgentRules.Defaults.WithRun("claude-code", run: null)), StringComparison.Ordinal);
    }

    /// <summary>
    /// A file keypaste 1.0.0 wrote, each agent's run a number, reads as the same rules: 1 as the agent's own On, 0 as following Every
    /// agent, whose run is off, so no agent may run more than it could; the seal covers the text as 1.0.0 wrote it, and this keypaste
    /// would write it in its own form.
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
        Assert.True(read.HoldsEarlierForm);
        Assert.False(read.Rules.EveryAgentRuns);
        Assert.Equal((true, (bool?)null), (read.Rules.RunFor("claude-code"), read.Rules.RunFor("cursor")));
        Assert.Equal((true, false, false), (read.Rules.Runs("claude-code"), read.Rules.Runs("cursor"), read.Rules.Runs("gemini-cli")));
        // Its rules by category are not read: every type starts at its default until the upgrade's notice.
        Assert.Empty(read.Rules.Rules);
        Assert.Equal(AccessRule.Ask, read.Rules.ForTarget(new RuledType(FieldType.Note)).Rule);
        Assert.DoesNotContain("password", AgentRulesFile.Canonical(read.Rules), StringComparison.Ordinal);
        Assert.DoesNotContain("run = 0", AgentRulesFile.Canonical(read.Rules), StringComparison.Ordinal);
        Assert.Contains("run = \"on\"", AgentRulesFile.Canonical(read.Rules), StringComparison.Ordinal);
    }

    /// <summary>
    /// A file without its format version, as keypaste 1.0.2 wrote it, reads with its rules by category, its usernames switch and every
    /// remembered answer but an Always block left out, counting each, and is covered as it was written; this keypaste writes it with its version.
    /// </summary>
    [Fact]
    public void A_file_keypaste_102_wrote_keeps_only_its_always_block_answers_and_counts_what_it_resets()
    {
        const string allowed = "0123456789abcdef0123456789abcdef";
        const string blocked = "fedcba9876543210fedcba9876543210";
        var written = "[[rules]]\nusername = \"shown\"\nrun = \"on\"\npassword = \"allow\"\n"
            + "\n[[agent]]\nname = \"claude-code\"\nnotes = \"allow\"\n"
            + $"\n[[always]]\nagent = \"claude-code\"\nitem = \"{allowed}\"\nfield = \"password\"\nrule = \"allow\"\n"
            + $"\n[[always]]\nagent = \"claude-code\"\nitem = \"{blocked}\"\nfield = \"password\"\nrule = \"block\"\n"
            + $"\n[[pick]]\nagent = \"claude-code\"\nname = \"Mail\"\nfield = \"password\"\nitem = \"{allowed}\"\n";
        System.IO.File.WriteAllText(File.Path, written);

        Assert.True(File.TryReadFile(out var read, out var problem), problem);

        Assert.Equal(written, read.Covered);
        Assert.True(read.HoldsEarlierForm);
        Assert.Equal(5, read.Reset);
        Assert.Equal([new RememberedAnswer("claude-code", blocked, "password", AccessRule.Block)], read.Rules.Answers);
        Assert.Empty(read.Rules.Picks);
        Assert.True(read.Rules.EveryAgentRuns);

        var canonical = AgentRulesFile.Canonical(read.Rules);
        Assert.StartsWith("[[rules]]\nformat = 2\n", canonical, StringComparison.Ordinal);
        Assert.DoesNotContain(allowed, canonical, StringComparison.Ordinal);
        Assert.Contains(blocked, canonical, StringComparison.Ordinal);

        Assert.True(File.TryWrite(read.Rules, seal: null, out problem), problem);
        Assert.True(File.TryReadFile(out var again, out problem), problem);
        Assert.Equal((false, 0), (again.HoldsEarlierForm, again.Reset));
        Assert.Equal(read.Rules, again.Rules);
    }

    [Fact]
    public void A_file_a_newer_keypaste_wrote_is_not_read()
    {
        System.IO.File.WriteAllText(File.Path, "[[rules]]\nformat = 3\n");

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

    [Fact]
    public void Removing_an_agent_leaves_it_following_every_agents_run()
    {
        var rules = AgentRules.Defaults.WithRun("claude-code", run: true).Without("claude-code");

        Assert.False(rules.Runs("claude-code"));
        Assert.True((rules with { EveryAgentRuns = true }).Runs("claude-code"));
        Assert.Empty(rules.Agents);
        Assert.Throws<ArgumentException>(() => AgentRules.Defaults.WithRun("*", run: true));
    }
}
