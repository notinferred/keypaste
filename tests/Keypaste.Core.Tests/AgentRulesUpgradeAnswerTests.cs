using Keypaste.Core.Agents;
using Keypaste.Core.Approval;
using Keypaste.Core.Clients;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Keypaste.Local;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// What a file of 1.1.2 says, each wide yes for everything and values read as they were then, against what the upgraded rules answer each kind
/// of program under the tool's name, whatever they say and whatever became of the vault since: none is answered more freely.
/// </summary>
/// <remarks>
/// An agent whose own yes no longer speaks of web requests goes by what is set for all agents there. Where that asks in one environment of a
/// project it refuses, the agent's yes had left only the refusal, so there it is asked about as every agent is.
/// </remarks>
[Trait("Level", "Integration")]
public sealed class AgentRulesUpgradeAnswerTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
    private static readonly AccessActions[] _actions = [.. Enum.GetValues<AccessActions>().Where(action => int.PopCount((int)action) == 1)];
    private static readonly Who[] _askers = [Who.AllAgents, Who.Agent("claude-code"), Who.Agent("codex"), Who.Terminals];
    private static readonly Program[] _programs = Enum.GetValues<Program>();
    private static readonly RuledType[] _kinds = [new(FieldType.Secret), new(FieldType.PrivateKey), new(FieldType.OneTimeCode), new(FieldType.OneTimeCode, SetupKey: true), new(FieldType.Note)];
    private static readonly string[] _fields = ["KEY", "OLD", "NEW", "password"];
    private static readonly string[] _names = ["dev-key", "prod-key", "both", "blog-key", "login"];

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-upgrade-answers-").FullName;
    private readonly Vault _vault;
    private readonly VaultIdentity _identity;
    private readonly List<AccessPlace> _places;
    private readonly KnownVault _known;

    public AgentRulesUpgradeAnswerTests()
    {
        _vault = ClaimedVault.Create(Path.Combine(_directory, "vault.kdbx"), EnvStoreTests.MasterPassword);
        _identity = VaultIdentity.Of(_directory, _vault.Path);
        Assert.Equal(GroupOutcome.Created, _vault.CreateGroup(string.Empty, "keys", out _));

        foreach (var (name, tags) in _names.Zip([["env:shop"], ["env:shop:prod"], ["env:shop", "env:shop:prod"], ["env:blog"], (string[])[]]))
        {
            _vault.CreateEntry(new VaultEntry { GroupPath = "keys", Title = name, Password = "made up" }, [new FieldWrite("KEY", "made up", Protect: true), new FieldWrite("OLD", "made up", Protect: true)], []);
            Assert.All(tags, tag => Assert.True(_vault.AddTag(Name(name), tag)));
        }

        ProjectRecords.EnsurePlace(_vault, "shop", "dev");
        ProjectRecords.EnsurePlace(_vault, "shop", "prod");
        ProjectRecords.EnsurePlace(_vault, "blog", "dev");
        _known = AccessMaps.Known(_vault, "v1", _identity);
        var folder = _vault.ReadAccessPlaces().Items.First(item => item.Name == Name("login")).Folders[0];
        _places =
        [
            AccessPlace.Everywhere,
            new() { Vault = "v1" },
            new() { Vault = "v1", InSight = true },
            new() { Vault = "v1", Folder = folder, FolderName = "keys" },
            new() { Vault = "v1", Pattern = "keys/*key" },
            .. Enum.GetValues<StageKind>().Select(kind => new AccessPlace { Vault = "v1", Stages = kind }),
            .. Enum.GetValues<FieldGroup>().Select(group => new AccessPlace { Vault = "v1", Fields = group }),
            .. new[] { ("shop", null), ("shop", "dev"), ("shop", "prod"), ("blog", null), ("blog", "dev") }.Select(place => AccessMaps.PlaceIn(_vault, "v1", place.Item1, place.Item2)),
            .. _names.Select(name => new AccessPlace { Vault = "v1", Item = _vault.EntryUuid(Name(name)) }),
            .. _names.SelectMany(name => _fields.Select(field => new AccessPlace { Vault = "v1", Item = _vault.EntryUuid(Name(name)), Field = RequestSubject.OfField(field) })),
        ];
    }

    /// <summary>Who asks once the rules are upgraded.</summary>
    public enum Program
    {
        /// <summary>One whose tool the person hasn't been asked about, as in a read-only vault.</summary>
        NotConfirmed = 0,

        /// <summary>The maker's own, of a tool confirmed as that maker's.</summary>
        ItsMakers = 1,

        /// <summary>The run a tool without a maker was confirmed in.</summary>
        ItsRun = 2,

        /// <summary>Any, where the person chose that.</summary>
        AnyProgram = 3,

        /// <summary>Another run of a tool without a maker.</summary>
        AnotherRun = 4,

        /// <summary>One whose maker nothing says, under the name of a tool confirmed as its maker's.</summary>
        NotProven = 5,

        /// <summary>One another maker signed.</summary>
        Differs = 6,
    }

    /// <summary>What happened to the vault between the rules being said and being upgraded.</summary>
    public enum Since
    {
        /// <summary>Nothing.</summary>
        Nothing = 0,

        /// <summary>A project was deleted.</summary>
        ProjectDeleted = 1,

        /// <summary>A stage was deleted.</summary>
        StageDeleted = 2,

        /// <summary>A deleted project came back from Trash, with other IDs.</summary>
        ProjectRestored = 3,

        /// <summary>A field was renamed, and another given its name.</summary>
        FieldRenamed = 4,

        /// <summary>An item was taken out of its stage.</summary>
        ItemLeft = 5,

        /// <summary>The vault was moved or copied, and the person has not said which.</summary>
        MayBeACopy = 6,
    }

    public void Dispose()
    {
        _vault.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData(Since.Nothing, 701)]
    [InlineData(Since.ProjectDeleted, 702)]
    [InlineData(Since.StageDeleted, 703)]
    [InlineData(Since.ProjectRestored, 704)]
    [InlineData(Since.FieldRenamed, 705)]
    [InlineData(Since.ItemLeft, 706)]
    [InlineData(Since.MayBeACopy, 707)]
    public void No_answer_is_looser_once_upgraded(Since since, int seed)
    {
        var random = new Random(seed);
        Happen(since);
        var known = since == Since.MayBeACopy ? _known with { Key = "another path" } : _known;
        HashSet<(AccessActions, AccessRule, AccessRule)> given = [];
        HashSet<(Program, AccessRule, AccessRule)> gotten = [];
        List<string> wrong = [];

        for (var round = 0; round < 250; round++)
        {
            var written = Any(random) with { Vaults = [known] };
            var upgraded = AgentRulesUpgrade.FromSecond(AgentRules.Defaults with { Sentences = written }).Sentences;
            Assert.Equal(upgraded.Count, upgraded.Access.Cast<AccessStatement>().Concat(upgraded.Seen).Select(sentence => sentence.Id).Distinct().Count());
            Assert.DoesNotContain(upgraded.Access, sentence => sentence.Answer == AccessRule.Allow && sentence.Actions.HasFlag(AccessActions.Read));
            var earlier = AsBefore(written);
            var before = LinkedAccess.Read(_vault, _identity, earlier);
            var after = LinkedAccess.Read(_vault, _identity, upgraded);
            // An earlier exclusion outside projects had no say inside one. The other settings still decided there.
            var inProjects = earlier.Seen.Any(OutsideOnly) ? LinkedAccess.Read(_vault, _identity, earlier with { Seen = [.. earlier.Seen.Where(sentence => !OutsideOnly(sentence))] }) : before;
            Dictionary<(Who, Program), AgentAccess> asking = [];

            static bool OutsideOnly(SightSentence sentence) => sentence is { Who.Kind: AskerKind.Agent, Sight: Sight.Unlisted, Place.Stages: StageKind.None };

            foreach (var (was, now, what) in from name in _names
                                             from field in _fields
                                             from action in _actions
                                             let who = _askers[random.Next(_askers.Length)]
                                             let kind = _kinds[random.Next(_kinds.Length)]
                                             let time = random.Next(2) == 0 ? _now : _now.AddDays(2)
                                             let program = _programs[random.Next(_programs.Length)]
                                             let was = Before(who, action, name, field, kind, time)
                                             let now = Now(who, program, action, name, field, kind, time)
                                             select (was, now, (who, program, action, name, field, kind, time)))
            {
                given.Add((what.action, was, now));
                gotten.Add((what.program, was, now));
                var isTheTool = what.who.Kind != AskerKind.Agent || what.program is Program.ItsMakers or Program.ItsRun or Program.AnyProgram;
                var isLooser = DecidedRule.Strictness(now) < DecidedRule.Strictness(was) && !IsAskedOfAllAgents(written, before, what.who, what.action, what.name, what.field, what.kind, what.time, now);

                if (isLooser || (now == AccessRule.Allow && (!isTheTool || what.action == AccessActions.WebRequests)))
                {
                    wrong.Add($"{was}->{now} {what}: {string.Join(" | ", written.Access.Where(sentence => sentence.Id.StartsWith('s')).Select(Told))}");
                }
            }

            AccessRule Before(Who who, AccessActions action, string name, string field, RuledType kind, DateTimeOffset time)
            {
                var access = !ReferenceEquals(inProjects, before) && before.StagesOf(_vault.EntryUuid(Name(name))!).Any() ? inProjects : before;
                var request = Request(access, who, action, name, field, kind);
                if (request.Sees(time).Sight != Sight.Shown && Request(after, who, action, name, field, kind).Sees(time).Sight == Sight.Shown)
                {
                    wrong.Add($"{who} can now see {name} {field} under {string.Join(" | ", written.Seen)}");
                }

                var answer = request.Decide(time).Answer;
                return answer == AccessRule.Allow && who == Who.AllAgents ? AccessRule.Ask : answer;
            }

            AccessRule Now(Who who, Program program, AccessActions action, string name, string field, RuledType kind, DateTimeOffset time)
            {
                if (who == Who.Terminals)
                {
                    return Answer(after, who, action, name, field, kind, time);
                }

                if (!asking.TryGetValue((who, program), out var access))
                {
                    asking.Add((who, program), access = Asking(after, who.Name, program));
                }

                return access.Decide((linked, one) => Request(linked, one, action, name, field, kind).Decide(time)).Answer;
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count}, such as {wrong.MinBy(text => text.Length)}");
        Assert.Equal(since != Since.MayBeACopy, given.Contains((AccessActions.WebRequests, AccessRule.Allow, AccessRule.Ask)));
        Assert.Contains((AccessActions.Make, AccessRule.Ask, AccessRule.Ask), given);
        Assert.All([AccessRule.Ask, AccessRule.Block], answer => Assert.Contains((AccessActions.Commands, answer, answer), given));
        Assert.All(_programs, program => Assert.Contains((program, AccessRule.Block, AccessRule.Block), gotten));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_the_earlier_file_showed_has_a_row_that_can_remove_it(bool isPattern)
    {
        var who = Who.Agent("codex");
        var defaults = AccessSentences.Defaults;
        string[] patterns = ["keys/*key"];
        Assert.True(EntryExposure.TryCreate(patterns, out var exposure, out var problem), problem);
        var shownBefore = _names.Where(name => isPattern
            ? exposure.Permits(Name(name), _vault.Tags(Name(name))!, "KEY")
            : _vault.Tags(Name(name))!.Any(tag => ProjectTag.Read(tag).Kind == ProjectTagKind.Member)).ToList();
        var seen = isPattern ? AccessConversion.Seen("codex", patterns, "v1", isReached: true) : new SightSentence[]
        {
            new("none", Who.AllAgents, _places[1], Sight.Unlisted),
            new("folder", Who.AllAgents, _places[3], Sight.Shown),
            new("own", who, new AccessPlace { Vault = "v1", Stages = StageKind.None }, Sight.Unlisted),
        };
        var written = defaults with { Vaults = [_known], Seen = [.. defaults.Seen, .. seen] };
        var upgraded = isPattern ? written : AgentRulesUpgrade.FromSecond(AgentRules.Defaults with { Sentences = written }).Sentences;
        var current = LinkedAccess.Read(_vault, _identity, upgraded);
        AgentScopePage page = new(current, who, VaultContents.Read(_vault));

        Assert.Equal(shownBefore, _names.Where(name => SightOf(current, name) == Sight.Shown));
        Assert.Equal(Sight.Shown, SightOf(current, "dev-key"));
        Assert.NotEqual(Sight.Shown, SightOf(current, "login"));
        var pick = Assert.Single(page.Picks);
        Assert.Contains(isPattern ? "keys/*key" : "keys", pick.Name, StringComparison.Ordinal);
        var after = LinkedAccess.Read(_vault, _identity, page.Remove(pick)(current));
        Assert.NotEqual(Sight.Shown, SightOf(after, "dev-key"));
        Assert.Empty(new AgentScopePage(after, who, VaultContents.Read(_vault)).Picks);

        Sight SightOf(LinkedAccess access, string name) => access.Request(who, AccessActions.Commands, _vault.EntryUuid(Name(name))!, RequestSubject.OfField("KEY"), new RuledType(FieldType.Secret))!.Sees(_now).Sight;
    }

    [Theory]
    [InlineData(AccessActions.Make, AccessRule.Block)]
    [InlineData(AccessActions.Make, AccessRule.Allow)]
    [InlineData(AccessActions.Replace, AccessRule.Block)]
    [InlineData(AccessActions.Replace, AccessRule.Allow)]
    public void A_setting_for_making_or_replacing_a_secret_can_be_removed_without_changing_use(AccessActions action, AccessRule earlier)
    {
        var who = Who.Agent("codex");
        var place = AccessMaps.PlaceIn(_vault, "v1", "shop");
        var use = new AccessSentence("use", who, AccessActions.Commands, place, null, AccessRule.Ask);
        var setting = new AccessSentence("other", who, action, place, null, earlier);
        var written = AccessSentences.Defaults with { Vaults = [_known], Access = [.. AccessSentences.Defaults.Access, use, setting] };
        var upgraded = AgentRulesUpgrade.FromSecond(AgentRules.Defaults with { Sentences = written });
        var current = LinkedAccess.Read(_vault, _identity, upgraded.Sentences);
        var page = new AgentAccessTree(current, who, VaultContents.Read(_vault), _now);

        var row = Assert.Single(page.Top(), row => row.Place.Project == place.Project && row.Actions == action);
        Assert.Equal(earlier == AccessRule.Block ? AccessRule.Block : AccessRule.Ask, row.Said);
        Assert.Same(current.Sentences, page.Change(row, AccessRule.Allow).Write(current));
        var after = page.Clear(row)(current);
        Assert.DoesNotContain(after.Access, said => said.Id == setting.Id);
        Assert.Contains(after.Access, said => said.Id == use.Id && said.Answer == AccessRule.Ask);
    }

    [Fact]
    public void A_project_no_longer_in_the_vault_has_a_choice_that_names_it_and_can_be_removed()
    {
        var who = Who.Agent("codex");
        var earlier = AccessSentences.Defaults;
        var written = earlier with
        {
            Vaults = [_known],
            Seen = [.. earlier.Seen, new SightSentence("none", Who.AllAgents, _places[1], Sight.Unlisted),
                new SightSentence("missing", Who.AllAgents, _places[1] with { Project = "lost1234" }, Sight.Shown),
                new SightSentence("agent", who, _places[1] with { Stages = StageKind.None }, Sight.Unlisted)],
        };
        var upgraded = AgentRulesUpgrade.FromSecond(AgentRules.Defaults with { Sentences = written });
        var current = LinkedAccess.Read(_vault, _identity, upgraded.Sentences);
        var scope = new AgentScopePage(current, who, VaultContents.Read(_vault));
        var pick = Assert.Single(scope.Picks);
        Assert.Contains("lost1234", pick.Name, StringComparison.Ordinal);
        var kept = LinkedAccess.Read(_vault, _identity, scope.Remove(pick)(current));
        Assert.Empty(SeenChoice.Of(kept, who).Projects);
        Assert.Contains("lost1234", SeenChoice.Of(kept, Who.AllAgents).Projects);
    }

    [Fact]
    public void Removing_an_earlier_project_pattern_does_not_untick_its_replacement()
    {
        var who = Who.Agent("codex");
        var project = AccessMaps.PlaceIn(_vault, "v1", "shop", null);
        var earlier = AccessSentences.Defaults with { Vaults = [_known] };
        var shown = LinkedAccess.Read(_vault, _identity, earlier with
        {
            Seen = [.. earlier.Seen, new SightSentence("own", who, _places[1], Sight.Unlisted), new SightSentence("pattern", who, project with { Pattern = "keys/*key" }, Sight.Shown)],
        });
        var contents = VaultContents.Read(_vault);
        var page = new AgentScopePage(shown, who, contents);
        var remove = page.Remove(Assert.Single(page.Picks));
        var later = LinkedAccess.Read(_vault, _identity, earlier with
        {
            Seen = [.. earlier.Seen, new SightSentence("own", who, _places[1], Sight.Unlisted), new SightSentence("whole", who, project, Sight.Shown)],
        });

        Assert.Same(later.Sentences, remove(later));
    }

    // Nothing was kept of what a wide yes was given for, so it covered all there was.
    private static AccessSentences AsBefore(AccessSentences written) => written.Reading([.. _askers.Where(who => who.Kind == AskerKind.Agent && written.Seen.Any(seen => seen.Who == who && seen.Sight != Sight.Never))]) with
    {
        Access = [.. written.Access.Select(said => said.Answer == AccessRule.Allow && said.Place.IsWide ? said with { Kept = TestRules.Everything } : said)],
    };

    /// <summary>A yes to use keys goes on for commands, for what was seen then; one to read ends, and one to make or replace asks.</summary>
    [Fact]
    public void A_yes_to_use_keys_is_for_commands_and_one_to_make_or_replace_them_asks()
    {
        AccessSentence[] said =
        [
            new("use", _askers[1], AccessActions.Use, _places[1], null, AccessRule.Allow) { Picks = ["a pick"], End = AccessEnd.At(_now) },
            new("read", _askers[1], AccessActions.Read, _places[1], null, AccessRule.Allow),
            new("both", _askers[2], AccessActions.Read | AccessActions.Make, _places[1], null, AccessRule.Allow) { Picks = ["a pick"], End = AccessEnd.At(_now) },
            new("replace", Who.AllAgents, AccessActions.Replace, _places[2], null, AccessRule.Allow),
            new("ask", Who.AllAgents, AccessActions.Use | AccessActions.Make, _places[3], null, AccessRule.Ask),
        ];

        var upgraded = Upgraded(said);

        Assert.Equal(said[0] with { Actions = AccessActions.Commands, Kept = null }, upgraded[0] with { Kept = null });
        Assert.Equal([new AccessPlace { Vault = "v1", Stages = StageKind.Any }], upgraded[0].Kept!.Places);
        Assert.Equal((0, false), (upgraded[0].Kept!.Kinds.Count, upgraded[0].Kept!.HasPrivateKeys));
        Assert.Equal((AccessActions.Make, AccessRule.Ask, said[2].End, 0), (upgraded[1].Actions, upgraded[1].Answer, upgraded[1].End, upgraded[1].Picks.Count));
        Assert.Equal([said[3] with { Answer = AccessRule.Ask }, said[4]], upgraded.Skip(2));
        Assert.Equal(upgraded.Select(sentence => sentence.Id), Upgraded(said).Select(sentence => sentence.Id));

        // Beside a never the yes only ends, since an ask there could outlast what the yes was for and lift it.
        AccessSentence never = new("never", Who.AllAgents, AccessActions.Use | AccessActions.Replace, _places[0], null, AccessRule.Block);
        Assert.Equal([never], Upgraded([said[2], said[3], never]));

        static List<AccessSentence> Upgraded(IReadOnlyList<AccessSentence> said) =>
            [.. AgentRulesUpgrade.FromSecond(AgentRules.Defaults with { Sentences = AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, .. said] } }).Sentences.Access.Skip(AccessSentences.Defaults.Access.Count)];
    }

    /// <summary>
    /// The one refusal the upgrade turns into a question: an agent's own yes to use keys, once for commands alone, says nothing of web requests,
    /// so there it goes by all agents, who are asked in one environment of a project that refuses them. Commands stay refused.
    /// </summary>
    [Fact]
    public void A_web_request_all_agents_are_asked_about_is_asked_of_an_agent_with_a_yes_of_its_own()
    {
        var (project, stage) = (AccessMaps.PlaceIn(_vault, "v1", "shop"), AccessMaps.PlaceIn(_vault, "v1", "shop", "dev"));
        var written = AccessMaps.Over(
            [_known],
            [
                new("never", Who.AllAgents, AccessActions.Use, project, null, AccessRule.Block),
                new("ask", Who.AllAgents, AccessActions.Use, stage, null, AccessRule.Ask),
                new("yes", _askers[1], AccessActions.Use, new AccessPlace { Vault = "v1", Stages = StageKind.Any }, null, AccessRule.Allow),
            ]);
        var upgraded = AgentRulesUpgrade.FromSecond(AgentRules.Defaults with { Sentences = written }).Sentences;

        Assert.Equal((AccessRule.Block, AccessRule.Block), Used(AsBefore(written)));
        Assert.Equal((AccessRule.Block, AccessRule.Ask), Used(upgraded));

        (AccessRule Commands, AccessRule Web) Used(AccessSentences sentences)
        {
            var access = LinkedAccess.Read(_vault, _identity, sentences);
            return (Answer(access, _askers[1], AccessActions.Commands, "dev-key", "KEY", _kinds[0], _now), Answer(access, _askers[1], AccessActions.WebRequests, "dev-key", "KEY", _kinds[0], _now));
        }
    }

    /// <summary>
    /// The one case a refusal may become a question in: a web request of an agent whose own yes to use keys spoke of them, where all agents
    /// were asked and are asked still.
    /// </summary>
    private bool IsAskedOfAllAgents(AccessSentences written, LinkedAccess before, Who who, AccessActions action, string name, string field, RuledType kind, DateTimeOffset time, AccessRule now) =>
        action == AccessActions.WebRequests && now == AccessRule.Ask
        && written.Access.Any(sentence => sentence.Who == who && who.Kind == AskerKind.Agent && sentence.Answer == AccessRule.Allow && sentence.Actions.HasFlag(AccessActions.WebRequests))
        && Answer(before, Who.AllAgents, action, name, field, kind, time) == AccessRule.Ask;

    /// <summary>What decides for a program that gives a tool's name, or none.</summary>
    private static AgentAccess Asking(LinkedAccess linked, string? name, Program program)
    {
        InputPeer run = new(4001, 17, null);
        var anthropic = ToolMaker.Anthropic;
        AskingAgent asker = new(name, "conn-1")
        {
            Run = program == Program.AnotherRun ? run with { Pid = 4002 } : run,
            Maker = program switch { Program.ItsMakers => new AgentMaker(MakerCheck.Matches, anthropic.Name), Program.Differs => new AgentMaker(MakerCheck.Differs, anthropic.Name), _ => AgentMaker.Unknown },
        };
        var known = _askers.Select(who => who.Name).OfType<string>().Select(each => new KnownAgent(each)
        {
            Confirmed = program == Program.NotConfirmed ? AgentConfirmation.NotAsked : AgentConfirmation.Yes,
            Maker = program is Program.ItsMakers or Program.NotProven or Program.Differs ? anthropic.Token : null,
            IsAnyProgram = program == Program.AnyProgram,
            Run = program is Program.ItsRun or Program.AnotherRun ? run : null,
        });
        return new AgentAccess(linked, AgentRules.Defaults with { Sentences = linked.Sentences, Agents = [.. known] }, asker, [], _now);
    }

    private void Happen(Since since)
    {
        string problem;

        switch (since)
        {
            case Since.ProjectDeleted or Since.ProjectRestored:
                Assert.True(ProjectDeletion.Preview(_vault, "shop").TryApply(_vault, out problem), problem);

                foreach (var recycled in since == Since.ProjectRestored ? _vault.ReadRecycled() : [])
                {
                    Assert.Equal(RestoreOutcome.Restored, _vault.RestoreRecycled(recycled.Id));
                }

                break;
            case Since.StageDeleted:
                Assert.True(StageRemoval.Preview(_vault, "shop", "prod").TryApply(_vault, out problem), problem);
                break;
            case Since.FieldRenamed:
                foreach (var name in _names)
                {
                    Assert.Equal(ItemEditOutcome.Edited, _vault.EditItem(Name(name), new ItemEdit { Fields = [new FieldEdit("OLD", "NEW")] }).Outcome);
                }

                break;
            case Since.ItemLeft:
                Assert.True(_vault.RemoveTags(Name("both"), ["env:shop:prod"]));
                Assert.True(_vault.RemoveTags(Name("dev-key"), ["env:shop"]));
                break;
            default:
                break;
        }
    }

    // Rules no screen wrote are tried as well: the file could hold them.
    private AccessSentences Any(Random random)
    {
        List<AccessSentence> said = [.. Enumerable.Range(0, random.Next(1, 7)).Select(number => Sentence(random, $"s{number}"))];
        var defaults = AccessSentences.Defaults;
        IEnumerable<AccessSentence> under = defaults.Access;

        if (random.Next(5) == 0)
        {
            var (ask, taken) = (defaults.Access[0], (AccessActions)random.Next(1, 256));
            under = [.. under.Skip(1), .. (ask.Actions & ~taken) is var left && left != AccessActions.None ? [ask with { Actions = left }] : (AccessSentence[])[]];
            said.Add(new AccessSentence("s9", ask.Who, taken, AccessPlace.Everywhere, null, (AccessRule)random.Next(3)) { IsDefault = true });
        }

        // Any three alone seldom meet: a refusal, an ask inside it and an agent's own yes over both, which holds the refusal up.
        if (random.Next(4) == 0)
        {
            var actions = (AccessActions)random.Next(1, 256);
            said.Add(new AccessSentence("s6", Who.AllAgents, actions, _places[random.Next(_places.Count)], null, AccessRule.Block));
            said.Add(new AccessSentence("s7", Who.AllAgents, actions, _places[random.Next(_places.Count)], null, AccessRule.Ask));
            said.Add(new AccessSentence("s8", _askers[random.Next(1, 3)], actions, _places[random.Next(3)], null, AccessRule.Allow));
        }

        return defaults with
        {
            Access = [.. under, .. said],
            Seen = [.. defaults.Seen, .. random.Next(3) == 0 ? [new SightSentence("seen", _askers[random.Next(3)], _places[random.Next(3) == 0 ? 0 : random.Next(5, _places.Count)], (Sight)random.Next(3))] : (SightSentence[])[]],
        };
    }

    private AccessSentence Sentence(Random random, string id)
    {
        var actions = random.Next(4) switch { 0 => AccessActions.Use, 1 => AccessActions.Make | (AccessActions)random.Next(0, 256), 2 => AccessActions.Use | AccessActions.Make, _ => (AccessActions)random.Next(1, 256) };
        var answer = (AccessRule)random.Next(3);
        var place = _places[random.Next(_places.Count)];
        return new AccessSentence(id, _askers[random.Next(4)], actions, place, random.Next(4) == 0 ? _kinds[random.Next(_kinds.Length)] : null, answer)
        {
            End = random.Next(5) switch { 0 => AccessEnd.AtLock, 1 => AccessEnd.At(_now.AddDays(1)), _ => null },
            HasEnded = answer == AccessRule.Allow && place.Project is not null && random.Next(6) == 0,
        };
    }

    private AccessRule Answer(LinkedAccess access, Who who, AccessActions action, string name, string field, RuledType kind, DateTimeOffset time) =>
        Request(access, who, action, name, field, kind).Decide(time).Answer;

    private AccessRequest Request(LinkedAccess access, Who who, AccessActions action, string name, string field, RuledType kind) =>
        access.Request(who, action, _vault.EntryUuid(Name(name))!, RequestSubject.OfField(field), kind)!;

    private static EntryName Name(string title) => new("keys", title);

    private static string Told(AccessSentence each) =>
        $"{each.Id} {each.Who.Name ?? $"{each.Who.Kind}"} {each.Answer} {each.Actions} {each.Kind?.Token} {each.Place} end={each.End?.Time} ended={each.HasEnded} default={each.IsDefault}";
}
