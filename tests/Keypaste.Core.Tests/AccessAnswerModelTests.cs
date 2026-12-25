using Keypaste.Core.Agents;
using Keypaste.Core.Projects;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The access design's rules written out again by hand, over the plain facts of a request, and compared with the answers given.</summary>
[Trait("Level", "Unit")]
public sealed class AccessAnswerModelTests
{
    private const string _vault = "v1";
    private static readonly string[] _items = [.. Enumerable.Range(1, 7).Select(number => number.ToString("x32", System.Globalization.CultureInfo.InvariantCulture))];
    private static readonly string _outer = new('a', 32);
    private static readonly string _inner = new('b', 32);
    private static readonly RuledType[] _kinds = [new(FieldType.Secret), new(FieldType.Text), new(FieldType.PrivateKey), new(FieldType.OneTimeCode), new(FieldType.OneTimeCode, SetupKey: true)];
    private static readonly AccessActions[] _actions = [AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests, AccessActions.Make, AccessActions.Save, AccessActions.Edit, AccessActions.Replace, AccessActions.DeleteForever];
    private static readonly Who[] _agents = [Who.AllAgents, Who.Agent("claude-code"), Who.Agent("codex"), Who.Agent("Claude-Code"), Who.Terminals];
    private static readonly MappedItem[] _held =
    [
        new(_items[0], new EntryName("services", "one"), ["env:shop"], []),
        new(_items[1], new EntryName("services", "two"), ["env:shop:prod"], [_outer]),
        new(_items[2], new EntryName("services", "three"), ["env:shop", "env:shop:prod"], [_inner, _outer]),
        new(_items[3], new EntryName("services", "four"), ["env:shop:prod-eu", "env:Shop", "env:caf\u00e9"], [_outer]),
        new(_items[4], new EntryName("services", "five"), [], [_inner, _outer]),
        new(_items[5], new EntryName("", "six/\u00e9 "), ["env:shop:Prod", "Env:shop", "other"], []),
        new(_items[6], new EntryName("services", "seven"), ["env:cafe\u0301", "env:Shop:live"], []),
    ];

    private static readonly string[] _projects = ["shop", "Shop", "caf\u00e9", "cafe\u0301"];
    private static readonly string[] _stages = ["dev", "prod", "prod-eu", "Prod", "live"];

    private static string ProjectId(string name) => $"project{Array.IndexOf(_projects, name)}";

    private static string StageId(string project, string stage) => $"stage{Array.IndexOf(_projects, project)}{Array.IndexOf(_stages, stage)}";

    private sealed record Asked(Who Who, AccessActions Action, string Item, string Field, RuledType Kind, KeyStage? AskedIn, MappedItem In);

    private static AccessRule Decide(LinkedAccess access, Asked request) =>
        access.Decide(access.Request(request.Who, request.Action, request.Item, request.Field, request.Kind, request.AskedIn)!, default).Answer;

    /// <summary>One sentence as plain facts. Its stage list says which stage names it is about, null for no such limit.</summary>
    private sealed record Fact(AccessSentence Sentence)
    {
        internal AccessPlace Place => Sentence.Place;

        internal bool Never => Sentence.Answer == AccessRule.Block;
    }

    [Theory]
    [InlineData(301)]
    [InlineData(302)]
    [InlineData(303)]
    [InlineData(304)]
    public void Generated(int seed)
    {
        var random = new Random(seed);
        Dictionary<string, (int Count, string Text)> looser = [];
        var (count, stricter) = (0, 0);
        HashSet<AccessRule> given = [];
        var stricterExample = string.Empty;
        var records = _projects.Select(name => new ProjectRecord(ProjectId(name), name, [.. _stages.Select(stage => new ProjectStageId(StageId(name, stage), stage))], [])).ToList();
        var map = AccessMaps.Of(_vault, records, [.. _held.Select(item => item with { Subjects = ["KEY", "OTHER"] })], _outer, _inner);

        for (var round = 0; round < 1500; round++)
        {
            List<AccessSentence> written = [.. Enumerable.Range(0, random.Next(1, 7)).Select(number => (AccessSentence)map.Said(Any(random, $"s{number}"), _vault))];
            var access = map.Follow(AccessMaps.Over([AccessMaps.Known(_vault)], []) with { Access = [.. AccessSentences.Defaults.Access.Concat(written).OrderBy(_ => random.Next())] });

            for (var ask = 0; ask < 40; ask++)
            {
                var item = _held[random.Next(_held.Length)];
                var tags = item.Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new KeyStage(tag.Project!, tag.Environment!)).ToList();
                var asked = random.Next(4) switch { 0 => null, 1 => new KeyStage("nowhere", "dev"), _ => tags.Count == 0 ? null : tags[random.Next(tags.Count)] };
                var request = new Asked(_agents[random.Next(_agents.Length)], _actions[random.Next(_actions.Length)], item.Id, random.Next(2) == 0 ? "KEY" : "OTHER", _kinds[random.Next(_kinds.Length)], asked, item);
                var expected = Expected(written, request, tags);
                var actual = Decide(access, request);
                count++;
                given.Add(actual);

                if (Rank(actual) < Rank(expected))
                {
                    var needed = written.ToList();

                    for (var at = needed.Count - 1; at >= 0; at--)
                    {
                        var fewer = needed.Where((_, index) => index != at).ToList();
                        var now = Decide(map.Follow(AccessMaps.Over([AccessMaps.Known(_vault)], fewer)), request);

                        if (Rank(now) < Rank(Expected(fewer, request, tags)))
                        {
                            needed = fewer;
                        }
                    }

                    var text = $"{request.Who} {request.Action} {request.Kind.Token} {request.Field} of {string.Join(",", request.In.Tags)} asked {asked}: {string.Join(" | ", needed.Select(Told))}";
                    var kind = $"{expected}->{actual} {(request.Action == AccessActions.Make ? "make" : "other")} {needed.Count}";
                    looser[kind] = looser.TryGetValue(kind, out var before) ? (before.Count + 1, before.Text.Length <= text.Length ? before.Text : text) : (1, text);
                }
                else if (Rank(actual) > Rank(expected))
                {
                    stricter++;
                    stricterExample = $"{expected}->{actual} {request.Who} {request.Action} {request.Kind.Token} {request.Field} of {string.Join(",", request.In.Tags)} asked {asked}: {string.Join(" | ", written.Select(Told))}";
                }
            }
        }

        Assert.True(stricter == 0, $"{stricter} stricter than expected, such as {stricterExample}");
        Assert.Equal(3, given.Count);
        Assert.True(looser.Count == 0, $"seed {seed}, {count} answers, {stricter} stricter\n" + string.Join("\n", looser.Select(each => $"Expected: [{each.Value.Count}x] {each.Key}: {each.Value.Text}")));
    }

    private static string Told(AccessSentence sentence) =>
        $"{sentence.Who} {sentence.Answer} {sentence.Actions} kind={sentence.Kind?.Token} v={sentence.Place.Vault} p={sentence.Place.Project}/{sentence.Place.Stage} stages={sentence.Place.Stages} folder={sentence.Place.Folder?[..1]} item={sentence.Place.Item?[^1..]} field={sentence.Place.Field?.Name}";

    private static AccessSentence Any(Random random, string id)
    {
        AccessPlace place = random.Next(10) switch
        {
            0 => AccessPlace.Everywhere,
            1 => new() { Vault = _vault },
            2 or 3 => new() { Vault = _vault, Project = ProjectId(_projects[random.Next(4)]) },
            4 => new() { Vault = _vault, Project = ProjectId("shop"), Stage = StageId("shop", random.Next(3) switch { 0 => "dev", 1 => "prod", _ => "prod-eu" }) },
            5 => new() { Stages = (StageKind)random.Next(4) },
            6 => new() { Vault = _vault, Folder = random.Next(2) == 0 ? _outer : _inner },
            7 or 8 => new() { Vault = _vault, Item = _items[random.Next(_items.Length)] },
            _ => new() { Vault = _vault, Item = _items[random.Next(_items.Length)], Field = random.Next(2) == 0 ? "KEY" : "OTHER" },
        };
        var actions = random.Next(4) switch { 0 => AccessActions.Use, 1 => AccessActions.Read, 2 => AccessActions.Read | AccessActions.Use, _ => (AccessActions)random.Next(1, 256) };
        return new AccessSentence(id, _agents[random.Next(3)], actions, place, random.Next(3) == 0 ? _kinds[random.Next(_kinds.Length)] : null, (AccessRule)random.Next(3));
    }

    private static int Rank(AccessRule answer) => answer switch { AccessRule.Allow => 0, AccessRule.Ask => 1, _ => 2 };

    private static AccessRule Expected(List<AccessSentence> written, Asked request, List<KeyStage> stages)
    {
        // The stage named decides where the item is in it; otherwise every stage does, the strictest winning.
        List<KeyStage?> judged = request.AskedIn is { } asked && stages.Contains(asked) ? [asked] : stages.Count > 0 ? [.. stages] : [null];
        return judged.Select(stage => InStage(written, request, stage)).MaxBy(Rank);
    }

    private static AccessRule InStage(List<AccessSentence> written, Asked request, KeyStage? stage)
    {
        if (request.Action != AccessActions.Make)
        {
            return One(written, request, stage, request.Action);
        }

        // Making follows using that stage's keys unless a sentence speaks of making. An override of using also takes over from what all
        // agents may make, but not from their ask or never.
        var making = written.Where(sentence => Speaks(sentence, request, stage, AccessActions.Make)).ToList();
        var overridesUse = written.Exists(sentence => sentence.Who != Who.AllAgents && (Speaks(sentence, request, stage, AccessActions.Commands) || Speaks(sentence, request, stage, AccessActions.WebRequests)));

        if (making.Exists(sentence => sentence.Who != Who.AllAgents) || (making.Count > 0 && !overridesUse))
        {
            return One(written, request, stage, AccessActions.Make);
        }

        AccessRule[] answers = [One(written, request, stage, AccessActions.Commands), One(written, request, stage, AccessActions.WebRequests), making.Count > 0 ? One(written, request, stage, AccessActions.Make) : AccessRule.Allow];
        return answers.MaxBy(Rank);
    }

    private static AccessRule One(List<AccessSentence> written, Asked request, KeyStage? stage, AccessActions action)
    {
        var all = Weigh([.. written.Where(sentence => Speaks(sentence, request, stage, action))], request, stage, action);

        // An ask that names no kind holds a key that must be named back, and lifts no never on it.
        List<AccessSentence> named = [.. written.Where(sentence => Speaks(sentence, request, stage, action) && (sentence.Kind is not null || sentence.Answer != AccessRule.Ask))];
        return request.Kind.NamedOnly && (named.Count > 0 || action != AccessActions.Make) ? new[] { all, Weigh(named, request, stage, action) }.MaxBy(Rank) : all;
    }

    private static AccessRule Weigh(List<AccessSentence> said, Asked request, KeyStage? stage, AccessActions action)
    {
        var speaking = said.Select(sentence => new Fact(sentence)).ToList();

        if (speaking.Count == 0)
        {
            // keypaste's own: everything asks, and the value of a key that must be named isn't read.
            return request.Kind.NamedOnly && action == AccessActions.Read ? AccessRule.Block : action == AccessActions.Make ? AccessRule.Block : AccessRule.Ask;
        }

        var own = speaking.Where(fact => fact.Sentence.Who != Who.AllAgents).ToList();

        // An override leaves all agents' sentences behind, but for a never it names no place in.
        var weighed = own.Count == 0 ? speaking : [.. own, .. speaking.Where(fact => fact.Sentence.Who == Who.AllAgents && fact.Never && !own.Exists(mine => Inside(mine, fact, request, stage)))];
        var last = weighed.Where(fact => !weighed.Exists(other => other != fact && Exacter(other, fact, request, stage))).ToList();
        return last.Select(fact => fact.Sentence.Answer).MaxBy(Rank);
    }

    // What is in no project isn't seen here, so a yes for it says nothing.
    private static bool Speaks(AccessSentence sentence, Asked request, KeyStage? stage, AccessActions action) =>
        ((sentence.Who == Who.AllAgents && request.Who != Who.Terminals) || sentence.Who == request.Who)
        && sentence.Actions.HasFlag(action)
        && (sentence.Kind == request.Kind || (sentence.Kind is null && (sentence.Answer != AccessRule.Allow || !request.Kind.NamedOnly)))
        && (sentence.Place.Item is null || sentence.Place.Item == request.In.Id)
        && (sentence.Place.Field is null || sentence.Place.Field.Name == request.Field)
        && (sentence.Place.Folder is null || request.In.Folders.Contains(sentence.Place.Folder))
        && (sentence.Place.Project is null || (stage is not null && sentence.Place.Project == ProjectId(stage.Project)))
        && (sentence.Place.Stage is null || (stage is not null && sentence.Place.Stage == StageId(stage.Project, stage.Stage)))
        && (sentence.Place.Stages is null || (sentence.Place.Stages == StageKind.None ? stage is null && sentence.Answer != AccessRule.Allow : stage is not null && (sentence.Place.Stages == StageKind.Any || (sentence.Place.Stages == StageKind.Production) == stage.Stage.StartsWith("prod", StringComparison.Ordinal))));

    private static bool Exacter(Fact one, Fact other, Asked request, KeyStage? stage) => AtLeast(one, other, request, stage) && !AtLeast(other, one, request, stage);

    private static bool AtLeast(Fact one, Fact other, Asked request, KeyStage? stage) =>
        (one.Sentence.Who != Who.AllAgents || other.Sentence.Who == Who.AllAgents)
        && Inside(one, other, request, stage);

    /// <summary>Whether each limit the wide one sets is met by what the small one says, for this item where it is now.</summary>
    private static bool Inside(Fact small, Fact wide, Asked request, KeyStage? stage)
    {
        var (one, other) = (small.Place, wide.Place);
        var kind = wide.Sentence.Kind is null || small.Sentence.Kind is not null || (one.Field is not null && other.Field is null);
        var field = other.Field is null || one.Field is not null;

        if (!kind || !field)
        {
            return false;
        }

        if (one.Item is not null)
        {
            return true;
        }

        var depths = request.In.Folders.ToList();
        return other.Item is null
            && (other.Vault is null || one.Vault is not null)
            && (other.Folder is null || (one.Folder is not null && depths.IndexOf(one.Folder) <= depths.IndexOf(other.Folder)))
            && (other.Project is null || one.Project is not null)
            && (other.Stage is null || one.Stage is not null)
            && other.Stages switch
            {
                null => true,
                StageKind.Any => one.Project is not null || one.Stages is not null,
                StageKind.None => one.Folder is not null || one.Stages == StageKind.None,
                var each => one.Stage is not null || one.Stages == each,
            };
    }
}
