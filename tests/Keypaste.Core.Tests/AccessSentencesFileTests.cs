using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Sentences in a vault's rules file: written and read back as they are, under the same seal, count and lock as its other rules.</summary>
[Trait("Level", "Integration")]
public sealed class AccessSentencesFileTests : IDisposable
{
    private const string _item = "0123456789abcdef0123456789abcdef";

    private static readonly AccessSentence _never = new("n1", Who.AllAgents, AccessActions.Read | AccessActions.Use, new AccessPlace { Fields = FieldGroup.Passwords }, null, AccessRule.Block);
    private static readonly AccessSentence _yes = new("y1", Who.Agent("claude-code"), AccessActions.Commands, new AccessPlace { Stages = StageKind.Development }, null, AccessRule.Allow);

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-sentences-").FullName;
    private readonly Vault _vault;
    private readonly AgentRulesFile _file;
    private readonly SealedAgentRules _rules;

    public AccessSentencesFileTests()
    {
        var path = Path.Combine(_directory, "vault.kdbx");
        var written = Path.Combine(AppContext.BaseDirectory, "UpgradeVaults", "v1.0.2", "rules");
        File.Copy(Path.Combine(written, "vault.kdbx"), path);
        _vault = ClaimedVault.Open(path, UpgradeFixture.Password);
        _file = AgentRulesFile.For(_directory, VaultIdentity.Of(_directory, path));
        Directory.CreateDirectory(Path.GetDirectoryName(_file.Path)!);
        File.Copy(Path.Combine(written, "agents.id"), _file.HomeIdPath);
        File.Copy(Path.Combine(written, "agents.toml"), _file.Path);
        _rules = new SealedAgentRules(_file, () => _vault, new RulesWrite(), Saved);
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>The file and the count the published 1.0.2 left hold, their Blocks are sentences before and after they are written, and nothing is a yes.</summary>
    [Fact]
    public void The_102_releases_rules_are_kept_as_sentences_and_its_file_stays_for_it()
    {
        var earlier = File.ReadAllBytes(_file.Path);
        var counted = EarlierCount();
        var before = Read(ignored: null);

        Assert.True(_rules.TryRewriteEarlierForm(() => true, () => [], out _, out var problem), problem);

        var after = Read(ignored: null);
        Assert.Equal(AgentRulesFile.Canonical(before), AgentRulesFile.Canonical(TestRules.WithoutConnections(after)));
        Assert.Contains(after.Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Who.Kind: AskerKind.AllAgents, Place.Fields: FieldGroup.Passwords });
        Assert.DoesNotContain(after.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);
        Assert.Equal(earlier, File.ReadAllBytes(_file.EarlierPath(AgentRulesUpgrade.FirstFormat)));
        Assert.Equal(counted, EarlierCount());
        Assert.Contains("\nformat = 3\n", File.ReadAllText(_file.Path), StringComparison.Ordinal);
    }

    /// <summary>An answer until keypaste locks holds for the unlock it was given in, also when keypaste stopped without locking, and the next change leaves it out of the file.</summary>
    [Fact]
    public void An_answer_until_the_lock_ends_with_its_unlock()
    {
        var until = _yes with { Id = "u1", End = AccessEnd.AtLock };
        Change(rules => rules with { Sentences = rules.Sentences with { Access = [.. rules.Sentences.Access, _yes, until] } });
        Assert.Contains(until, Read(ignored: null).Sentences.Access);

        var next = new SealedAgentRules(_file, () => _vault, new RulesWrite(), Saved);
        Assert.True(next.TryRead(out var held, out var problem), problem);
        Assert.Contains(_yes, held.Sentences.Access);
        Assert.DoesNotContain(until, held.Sentences.Access);

        Assert.True(next.TryChange(rules => rules.Connecting("codex"), out problem), problem);
        Assert.DoesNotContain("\"u1\"", File.ReadAllText(_file.Path), StringComparison.Ordinal);
    }

    /// <summary>1.0.2's file put back undoes nothing said since: only what either refuses holds, until the rules start over, and its kept copy outlasts every start.</summary>
    [Fact]
    public void The_102_releases_file_put_back_is_not_followed()
    {
        Change(rules => rules with { Sentences = rules.Sentences with { Access = [.. rules.Sentences.Access, _yes] } });
        var earlier = File.ReadAllBytes(_file.EarlierPath(AgentRulesUpgrade.FirstFormat));

        for (var time = 0; time < 5; time++)
        {
            File.WriteAllBytes(_file.Path, earlier);
            var held = Read(SealedAgentRules.IgnoredText);
            Assert.DoesNotContain(held.Sentences.Access, sentence => sentence.Answer == AccessRule.Allow);
            Assert.Contains(held.Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Place.Fields: FieldGroup.Passwords });

            Assert.True(_rules.TryStartOver(SealedAgentRules.IgnoredText, out var problem), problem);
            Assert.Contains(Read(ignored: null).Sentences.Access, sentence => sentence is { Answer: AccessRule.Block, Place.Fields: FieldGroup.Passwords });
        }

        Assert.Equal(earlier, File.ReadAllBytes(_file.EarlierPath(AgentRulesUpgrade.FirstFormat)));
    }

    /// <summary>Nothing of a change is kept where the earlier file can't be.</summary>
    [Fact]
    public void Without_a_copy_of_the_earlier_file_nothing_is_written()
    {
        var earlier = File.ReadAllBytes(_file.Path);
        Directory.CreateDirectory(_file.EarlierPath(AgentRulesUpgrade.FirstFormat));

        Assert.False(_rules.TryChange(rules => rules.Connecting("gemini-cli"), out var problem));

        Assert.Contains("could not be kept", problem, StringComparison.Ordinal);
        Assert.Equal(earlier, File.ReadAllBytes(_file.Path));
        Assert.False(Read(ignored: null).Knows("gemini-cli"));
    }

    /// <summary>The number a yes was written under is read with it and can't be changed under the seal, so a later keypaste knows what the yes was given for.</summary>
    [Theory]
    [InlineData("1", "no released version reads them")]
    [InlineData("4", "a newer keypaste wrote this file")]
    public void Only_this_forms_number_is_read(string number, string said)
    {
        Change(rules => rules with { Sentences = rules.Sentences with { Access = [.. rules.Sentences.Access, _yes] } });
        Assert.True(_file.TryReadFile(out var read, out var problem), problem);
        Assert.StartsWith("[[rules]]\nformat = 3\n", read.Covered, StringComparison.Ordinal);
        Assert.Contains(_yes, read.Rules.Sentences.Access);
        var written = File.ReadAllText(_file.Path);

        File.WriteAllText(_file.Path, written.Replace("format = 3", $"format = {number}", StringComparison.Ordinal));
        Assert.False(_rules.TryRead(out _, out problem));
        Assert.Contains(said, problem, StringComparison.Ordinal);

        File.WriteAllText(_file.Path, written.Replace("format = 3\n", string.Empty, StringComparison.Ordinal));
        Assert.False(_rules.TryRead(out _, out _));
    }

    /// <summary>A yes written into the file by anything else, or a never taken out of it, is not followed.</summary>
    [Theory]
    [InlineData("answer = \"block\"", "answer = \"allow\"")]
    [InlineData("fields = \"passwords\"", "fields = \"card\"")]
    public void A_sentence_changed_in_the_file_breaks_the_seal(string from, string to)
    {
        Change(rules => rules with { Sentences = AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, _never] } });
        File.WriteAllText(_file.Path, File.ReadAllText(_file.Path).Replace(from, to, StringComparison.Ordinal));

        Assert.Equal(AccessSentences.Defaults.Access, Read(SealedAgentRules.IgnoredText).Sentences.Access);
    }

    /// <summary>Every part a sentence can have comes back as it was, whatever the names in it hold.</summary>
    [Fact]
    public void Everything_a_sentence_says_comes_back()
    {
        const string odd = "a \"quoted\" 100% \\ name\n\ud83d\ude80 \ud800 end%";
        var time = AccessEnd.At(new DateTimeOffset(2027, 1, 2, 3, 4, 5, 678, TimeSpan.Zero));
        AccessPlace[] places =
        [
            AccessPlace.Everywhere,
            new() { Vault = "v1", InSight = true },
            new() { Vault = "v1", Project = "p", Stage = "s", Names = new ProjectNames(odd, "dev") },
            new() { Vault = "v1", Names = new ProjectNames("shop", null) { IsExpected = true } },
            new() { Vault = "v1", Folder = _item, FolderName = odd },
            new() { Vault = "v1", Item = _item, Field = RequestSubject.OfAttachment(odd) },
            new() { Vault = "v1", Item = _item, Field = RequestSubject.OfField("attachment:x") },
            new() { Pattern = "work/**" },
            .. Enum.GetValues<StageKind>().Select(kind => new AccessPlace { Stages = kind }),
            .. Enum.GetValues<FieldGroup>().Select(group => new AccessPlace { Vault = "v1", Fields = group }),
            .. Enum.GetValues<OutsideKind>().SelectMany(kind => new AccessPlace[] { new() { Vault = "v1", Outside = kind }, new() { Vault = "v1", Outside = kind, Folder = _item, FolderName = odd } }),
        ];
        ScopeKept kept = new([places[2], places[3], places[4], places[7], new() { Vault = "v1", Stages = StageKind.Any }, new() { Vault = "v1", Folder = _item, Stages = StageKind.Any }], Enum.GetValues<ItemKind>(), HasPrivateKeys: true);
        Who[] askers = [Who.AllAgents, Who.Terminals, Who.Agent("claude-code"), Who.Unnamed];
        RuledType?[] kinds = [null, .. RuledType.All];
        AccessEnd?[] ends = [null, AccessEnd.AtLock, time];
        var actions = Enum.GetValues<AccessActions>().Where(action => action != AccessActions.None).ToArray();
        List<AccessSentence> access = [.. Enumerable.Range(0, 200).Select(at => new AccessSentence($"a{at}", askers[at % askers.Length], actions[at % actions.Length] | actions[(at * 7) % actions.Length], places[at % places.Length], kinds[at % kinds.Length], (AccessRule)(at % 3))
        {
            End = ends[at % 3],
            HasEnded = at % 5 == 0,
            Kept = (AccessRule)(at % 3) == AccessRule.Allow && places[at % places.Length].IsWide ? at % 2 == 0 ? kept : new ScopeKept([], [], HasPrivateKeys: false) : null,
            SetsAside = at % 13 == 0 ? [.. Enumerable.Range(0, 60).Select(other => $"b{other}")] : [],
            OtherFields = at % 11 == 0 ? [.. Enumerable.Range(0, 100).Select(other => RequestSubject.OfField($"{odd}{other}{new string('x', 300)}"))] : [],
        })];
        var ask = AccessSentences.Defaults.Access[0];
        AccessSentences written = new(
            [.. AccessSentences.Defaults.Access.Skip(1), ask with { Actions = AccessActions.Read }, .. access],
            [.. AccessSentences.Defaults.Seen, .. Enum.GetValues<Sight>().Select(sight => new SightSentence($"s{sight}", Who.Agent("codex"), places[4], sight)), new SightSentence("off", Who.Agent("codex"), new AccessPlace { Vault = "v1", Outside = OutsideKind.Cards }, Sight.Unlisted)],
            [new ReadingSentence("r1", Who.AllAgents, IsOn: true), new ReadingSentence("r2", Who.Agent("codex"), IsOn: false) { SetsAside = ["a1", "a4"] }])
        {
            Together = [new TogetherSentence("t1", Who.AllAgents, 1), new TogetherSentence("t2", Who.Agent("codex"), SetRequestRules.MaximumFields)],
            Vaults = [new KnownVault("v1", "0123456789abcdef", _item, "a path"), new KnownVault("v2", "k", "r", "another")],
            Stages = [new KnownStage("s", IsProduction: true), new KnownStage("t", IsProduction: false)],
        };

        Change(rules => rules with { Sentences = written });
        var read = Read(ignored: null).Sentences;

        Assert.Equal(Order(written.Access).Select(Alone), Order(read.Access).Select(Alone));
        Assert.Equal(Order(written.Access).Select(sentence => sentence.OtherFields), Order(read.Access).Select(sentence => sentence.OtherFields));
        Assert.Equal(written.Seen, read.Seen);
        Assert.Equal(written.Reading.Select(sentence => sentence with { SetsAside = [] }), read.Reading.Select(sentence => sentence with { SetsAside = [] }));
        Assert.Equal(written.Reading.Select(sentence => sentence.SetsAside), read.Reading.Select(sentence => sentence.SetsAside));
        Assert.Equal(Order(written.Access).Select(sentence => sentence.SetsAside), Order(read.Access).Select(sentence => sentence.SetsAside));
        Assert.Equal(Keeps(written.Access), Keeps(read.Access));
        Assert.Equal(written.Together, read.Together);
        Assert.Equal(written.Vaults.Select(known => (known.Id, known.Key, known.Root)), read.Vaults.Select(known => (known.Id, known.Key, known.Root)));
        Assert.Equal(written.Stages, read.Stages);

        static IEnumerable<AccessSentence> Order(IEnumerable<AccessSentence> held) => held.OrderBy(sentence => sentence.Id, StringComparer.Ordinal);
        static AccessSentence Alone(AccessSentence sentence) => sentence with { OtherFields = [], Kept = null, SetsAside = [] };
        static IEnumerable<object> Keeps(IEnumerable<AccessSentence> held) => Order(held).Select(sentence => sentence.Kept).OfType<ScopeKept>().SelectMany(each => (IEnumerable<object>)[each.HasPrivateKeys, .. each.Places, .. each.Kinds.Cast<object>()]);
    }

    [Fact]
    public void A_choice_continues_under_its_own_id_when_two_names_cannot_share_a_line()
    {
        var vault = new AccessPlace { Vault = "v" };
        AccessPlace[] projects = [vault with { Project = new string('a', 4200) }, vault with { Project = new string('b', 4200) }];
        var scope = new SightSentence("scope", Who.AllAgents, vault, Sight.Unlisted) { Choices = projects };
        var yes = _yes with { Place = vault, Kept = new ScopeKept(projects, [], HasPrivateKeys: false) };
        var rules = AgentRules.Defaults with { Sentences = AccessSentences.Defaults with { Access = [yes], Seen = [scope] } };

        Assert.True(_file.TryWrite(rules, null, out var problem), problem);
        Assert.True(_file.TryRead(out var read, out problem), problem);
        Assert.Equal(projects, Assert.Single(read.Sentences.Seen).Shown);
        Assert.Equal(projects, Assert.Single(read.Sentences.Access).Kept!.Places);
    }

    [Fact]
    public void One_line_over_the_limit_refuses_the_whole_file()
    {
        const string rules = "[[rules]]\nformat = 3\n";
        File.WriteAllText(_file.Path, rules + new string('\n', AgentRulesFile.MaximumLines - 3));
        Assert.True(_file.TryRead(out _, out var problem), problem);

        File.AppendAllText(_file.Path, "\n");
        Assert.False(_file.TryRead(out _, out problem));
        Assert.Contains("lines", problem, StringComparison.Ordinal);
    }

    private const string _shown = "[[sight]]\nid = \"s\"\nwho = \"all\"\nsight = \"shown\"\nstages = \"any\"\n";
    private const string _choice = "[[access]]\nid = \"a\"\nwho = \"all\"\nallow = [\"read\"]\nkept = \"a\"\n[[kept]]\nid = \"a\"\nkinds = []\n[[kept]]\nid = \"a\"\n";

    /// <summary>What this keypaste can't read refuses the whole file, never the one sentence.</summary>
    [Theory]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nmay = [\"read\"]\nanswer = \"block\"\nunknown = \"x\"\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nmay = [\"fly\"]\nanswer = \"block\"\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nmay = [\"read\"]\nanswer = \"block\"\nstage = \"s\"\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"some\"\nmay = [\"read\"]\nanswer = \"block\"\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nmay = [\"read\"]\nanswer = \"block\"\nfolder = \"%zz\"\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nmay = [\"read\"]\nanswer = \"block\"\nends_with_run_of = \"gemini-cli\"\n")]
    [InlineData("[[access]]\nid = \"a\"\nagent = \"codex\"\nmay = [\"read\"]\nanswer = \"allow\"\nends_with_run_of = \"gemini-cli\"\n")]
    [InlineData("[[sight]]\nid = \"a\"\nwho = \"all\"\nsight = \"never\"\nin_sight = \"yes\"\n")]
    [InlineData("[[sight]]\nid = \"default-ask\"\nwho = \"all\"\nsight = \"never\"\n")]
    [InlineData("[[aside]]\nid = \"none\"\nids = [\"a\"]\n")]
    [InlineData("[[held]]\nid = \"none\"\nmay = [\"read\"]\nagents = [\"codex\"]\n")]
    [InlineData("[[kept]]\nid = \"a\"\nkinds = []\n")]
    [InlineData("[[kept]]\nid = \"none\"\nitems = [\"item\"]\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nmay = [\"read\"]\nanswer = \"allow\"\nkinds = [\"unknown\"]\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nmay = [\"read\"]\nanswer = \"block\"\nvault = \"v\"\n[[kept]]\nid = \"a\"\nprojects = [\"one\"]\n")]
    [InlineData("[[sight]]\nid = \"a\"\nwho = \"all\"\nsight = \"unlisted\"\nvault = \"v\"\n[[kept]]\nid = \"b\"\nitems = [\"item\"]\n")]
    [InlineData("[[sight]]\nid = \"a\"\nwho = \"all\"\nsight = \"unlisted\"\nprojects = \"none\"\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nallow = [\"read\"]\nkept = \"none\"\n")]
    [InlineData(_shown + _choice + "shown = \"s\"\nplaces = 0\n")]
    [InlineData(_shown + _choice + "shown = \"s\"\nplaces = 2\n")]
    [InlineData(_shown + _choice + "in_projects = \"s\"\nplaces = 1\n")]
    [InlineData(_shown + "[[sight]]\nid = \"t\"\nwho = \"all\"\nsight = \"never\"\n" + _choice + "shown = \"s\"\nplaces = 2\n")]
    [InlineData(_shown + "kept = \"s\"\n[[kept]]\nid = \"s\"\nkinds = []\n" + _choice + "shown = \"s\"\nplaces = 1\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nmay = [\"read\"]\nanswer = \"block\"\nask = [\"make\"]\n")]
    [InlineData("[[access]]\nid = \"a\"\nwho = \"all\"\nallow = [\"make\"]\nask = [\"make\"]\n")]
    [InlineData("[[aside]]\nid = \"none\"\nids = [\"a\"]\nprojects = [\"one\"]\n")]
    [InlineData("[[sight]]\nid = \"s\"\nwho = \"all\"\nsight = \"shown\"\nstages = \"any\"\nkept = \"s\"\n[[kept]]\nid = \"s\"\nkinds = []\n[[kept]]\nid = \"s\"\npattern = \"**\"\n")]
    [InlineData("[[others]]\nid = \"none\"\nfields = [\"KEY\"]\n")]
    [InlineData("[[without]]\nid = \"none\"\n")]
    [InlineData("[[together]]\nid = \"a\"\nwho = \"all\"\n")]
    [InlineData("[[together]]\nid = \"a\"\nwho = \"all\"\nmost = 0\n")]
    [InlineData("[[together]]\nid = \"a\"\nwho = \"all\"\nmost = 7\n")]
    [InlineData("[[together]]\nid = \"a\"\nwho = \"all\"\nmost = \"4\"\n")]
    [InlineData("[[together]]\nid = \"a\"\nwho = \"terminals\"\nmost = 4\n")]
    public void A_section_that_is_not_understood_refuses_the_file(string section)
    {
        File.WriteAllText(_file.Path, $"[[rules]]\nformat = 3\n\n{section}");
        Assert.False(_file.TryRead(out _, out _));
    }

    /// <summary>Every tool with no name is something only this form can say, so a file of the earlier one that names it is refused.</summary>
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void Only_this_form_says_every_tool_with_no_name(int format, bool isRead)
    {
        File.WriteAllText(_file.Path, $"[[rules]]\nformat = {format}\n\n[[access]]\nid = \"a\"\nwho = \"unnamed\"\nmay = [\"read\"]\nanswer = \"block\"\n");

        Assert.Equal(isRead, _file.TryRead(out _, out var problem));
        Assert.Equal(isRead, problem.Length == 0);
    }

    /// <summary>The control for what is refused above: a number in reach is read, and one raised by hand breaks the seal, so it never raises what an agent may ask for.</summary>
    [Fact]
    public void A_number_of_values_at_once_changed_by_hand_is_not_followed()
    {
        Change(rules => rules with { Sentences = AccessSentences.Defaults with { Together = [new TogetherSentence("t1", Who.AllAgents, 5)] } });
        Assert.Equal(5, Read(ignored: null).Sentences.MostTogether(Who.AllAgents));

        var written = File.ReadAllText(_file.Path);
        Assert.Contains("\nmost = 5\n", written, StringComparison.Ordinal);
        File.WriteAllText(_file.Path, written.Replace("\nmost = 5\n", "\nmost = 6\n", StringComparison.Ordinal));
        Assert.True(_rules.TryRead(out var held, out var problem), problem);
        Assert.NotNull(_rules.Ignored);
        Assert.Equal(4, held.Sentences.MostTogether(Who.AllAgents));
    }

    [Theory]
    [InlineData(AccessRule.Ask)]
    [InlineData(AccessRule.Block)]
    public void Only_a_yes_can_be_written_with_the_scope_it_covers(AccessRule answer)
    {
        var refused = _never with { Answer = answer };
        Change(rules => rules with { Sentences = AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, refused] } });
        var invalid = refused with { Kept = new ScopeKept([new AccessPlace { Stages = StageKind.Any }], [], HasPrivateKeys: false) };

        Assert.False(_rules.TryChange(rules => rules with { Sentences = rules.Sentences with { Access = [.. AccessSentences.Defaults.Access, invalid] } }, out _));
        Assert.Contains(refused, Read(ignored: null).Sentences.Access);
    }

    /// <summary>More than the file holds is refused with a reason, and the sentences before stay.</summary>
    [Fact]
    public void Too_many_sentences_are_refused()
    {
        Change(rules => rules with { Sentences = AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, _never] } });

        Assert.False(_rules.TryChange(rules => rules with { Sentences = rules.Sentences with { Access = [.. Enumerable.Range(0, AccessSentenceSections.Maximum + 1).Select(at => _never with { Id = $"n{at}" })] } }, out var problem));

        Assert.Contains("at most", problem, StringComparison.Ordinal);
        Assert.Contains(_never, Read(ignored: null).Sentences.Access);
    }

    private string? EarlierCount() =>
        _vault.ReadRecords(ReservedGroups.Keys, SealedAgentRules.CountField).Single(record => record.Title == SealedAgentRules.EarlierCountTitle(_file.HomeId()!)).Value;

    private void Change(Func<AgentRules, AgentRules> change) => Assert.True(_rules.TryChange(change, out var problem), problem);

    private AgentRules Read(string? ignored)
    {
        Assert.True(_rules.TryRead(out var rules, out var problem), problem);
        Assert.Equal(ignored, _rules.Ignored);
        return rules;
    }

    private AgentSave Saved(Func<Vault, bool> edit)
    {
        edit(_vault);
        _vault.Save();
        return AgentSave.Saved;
    }
}
