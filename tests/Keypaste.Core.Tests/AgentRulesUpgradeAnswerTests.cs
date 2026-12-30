using Keypaste.Core.Agents;
using Keypaste.Core.Home;
using Keypaste.Core.Projects;
using Keypaste.Core.Upgrades;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// Rules in the form of 1.1.2 against what the upgrade makes of them, whatever they say and whatever became of the vault since: a request to
/// read, run, save, edit or delete is answered the same, and one for a web request or a new secret no more freely.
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
        List<string> wrong = [];

        for (var round = 0; round < 250; round++)
        {
            var written = Any(random) with { Vaults = [known] };
            var upgraded = AgentRulesUpgrade.FromSecond(AgentRules.Defaults with { Sentences = written }).Sentences;
            Assert.Equal(upgraded.Count, upgraded.Access.Cast<AccessStatement>().Concat(upgraded.Seen).Select(sentence => sentence.Id).Distinct().Count());
            Assert.Equal(written.Seen, upgraded.Seen);
            var (before, after) = (LinkedAccess.Read(_vault, _identity, written), LinkedAccess.Read(_vault, _identity, upgraded));

            foreach (var (was, now, what) in from name in _names
                                             from field in _fields
                                             from action in _actions
                                             let who = _askers[random.Next(_askers.Length)]
                                             let kind = _kinds[random.Next(_kinds.Length)]
                                             let time = random.Next(2) == 0 ? _now : _now.AddDays(2)
                                             let was = Answer(before, who, action, name, field, kind, time)
                                             let now = Answer(after, who, action, name, field, kind, time)
                                             let ofAll = who.Kind == AskerKind.Agent ? Answer(before, Who.AllAgents, action, name, field, kind, time) : was
                                             select (was, now, (who, action, name, field, kind, time, ofAll)))
            {
                given.Add((what.action, was, now));
                var isLooser = DecidedRule.Strictness(now) < DecidedRule.Strictness(was) && !(now == AccessRule.Ask && now == what.ofAll);
                var isNarrowed = what.action is AccessActions.WebRequests or AccessActions.Make or AccessActions.Replace;

                if (isLooser || (now != was && !isNarrowed) || (what.action == AccessActions.WebRequests && now == AccessRule.Allow))
                {
                    wrong.Add($"{was}->{now} {what}: {string.Join(" | ", written.Access.Where(sentence => sentence.Id.StartsWith('s')).Select(Told))}");
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Count}, such as {wrong.MinBy(text => text.Length)}");
        Assert.Equal(since != Since.MayBeACopy, given.Contains((AccessActions.WebRequests, AccessRule.Allow, AccessRule.Ask)));
        Assert.Contains((AccessActions.Make, AccessRule.Ask, AccessRule.Ask), given);
        Assert.All([AccessRule.Ask, AccessRule.Block], answer => Assert.Contains((AccessActions.Commands, answer, answer), given));
    }

    /// <summary>What keypaste itself lets a person say is upgraded with every answer kept but a web request's.</summary>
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

        Assert.Equal([said[0] with { Actions = AccessActions.Commands }, said[1], said[2] with { Actions = AccessActions.Read }], upgraded.Take(3));
        Assert.Equal((AccessActions.Make, AccessRule.Ask, said[2].End, 0), (upgraded[3].Actions, upgraded[3].Answer, upgraded[3].End, upgraded[3].Picks.Count));
        Assert.Equal([said[3] with { Answer = AccessRule.Ask }, said[4]], upgraded.Skip(4));
        Assert.Equal(upgraded, Upgraded(said));

        // Beside a never the yes only ends, since an ask there could outlast what the yes was for and lift it.
        AccessSentence never = new("never", Who.AllAgents, AccessActions.Use | AccessActions.Replace, _places[0], null, AccessRule.Block);
        Assert.Equal([said[2] with { Actions = AccessActions.Read }, never], Upgraded([said[2], said[3], never]));

        static List<AccessSentence> Upgraded(IReadOnlyList<AccessSentence> said) =>
            [.. AgentRulesUpgrade.FromSecond(AgentRules.Defaults with { Sentences = AccessMaps.Over([], said) }).Sentences.Access.Skip(AccessSentences.Defaults.Access.Count)];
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

        Assert.Equal((AccessRule.Block, AccessRule.Block), Used(written));
        Assert.Equal((AccessRule.Block, AccessRule.Ask), Used(upgraded));

        (AccessRule Commands, AccessRule Web) Used(AccessSentences sentences)
        {
            var access = LinkedAccess.Read(_vault, _identity, sentences);
            return (Answer(access, _askers[1], AccessActions.Commands, "dev-key", "KEY", _kinds[0], _now), Answer(access, _askers[1], AccessActions.WebRequests, "dev-key", "KEY", _kinds[0], _now));
        }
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
        access.Request(who, action, _vault.EntryUuid(Name(name))!, RequestSubject.OfField(field), kind)!.Decide(time).Answer;

    private static EntryName Name(string title) => new("keys", title);

    private static string Told(AccessSentence each) =>
        $"{each.Id} {each.Who.Name ?? $"{each.Who.Kind}"} {each.Answer} {each.Actions} {each.Kind?.Token} {each.Place} end={each.End?.Time} ended={each.HasEnded} default={each.IsDefault}";
}
