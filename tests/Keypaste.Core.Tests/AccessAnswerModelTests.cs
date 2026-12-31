using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The access design's rules written out again by hand, over the plain facts of a request, and compared with the answers given.</summary>
[Trait("Level", "Unit")]
public sealed class AccessAnswerModelTests
{
    private const string _vault = "v1";
    private static readonly string[] _items = [.. Enumerable.Range(1, 9).Select(number => number.ToString("x32", System.Globalization.CultureInfo.InvariantCulture))];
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
        new(_items[7], new EntryName("services", "eight"), [], []) { Kind = ItemKind.Card },
        new(_items[8], new EntryName("services", "nine"), [], [_outer]) { Kind = ItemKind.Database },
    ];

    private static readonly string[] _projects = ["shop", "Shop", "caf\u00e9", "cafe\u0301"];
    private static readonly string[] _stages = ["dev", "prod", "prod-eu", "Prod", "live"];

    private static string ProjectId(string name) => $"project{Array.IndexOf(_projects, name)}";

    private static string StageId(string project, string stage) => $"stage{Array.IndexOf(_projects, project)}{Array.IndexOf(_stages, stage)}";

    private sealed record Asked(Who Who, AccessActions Action, string Item, string Field, RuledType Kind, KeyStage? AskedIn, MappedItem In);

    private static AccessRule Decide(LinkedAccess access, Asked request) =>
        access.Decide(access.Request(request.Who, request.Action, request.Item, request.Field, request.Kind, request.AskedIn)!, default).Answer;

    /// <summary>What can be found: every project or some, kinds outside them and one folder.</summary>
    private sealed record Found(string[]? Projects, OutsideKind[] Kinds, bool HasFolder)
    {
        internal bool Shows(Asked request, KeyStage? stage) =>
            (stage is not null && (Projects is null || Projects.Contains(stage.Project)))
            || (stage is null && Kinds.Contains(KindOf(request)))
            || (HasFolder && request.In.Folders.Contains(_outer) && request.Kind.Type != FieldType.PrivateKey);

        internal IEnumerable<(AccessPlace Place, Sight Sight)> Written =>
        [
            (new AccessPlace { Vault = _vault }, Sight.Unlisted),
            .. Projects is null ? [(new AccessPlace { Vault = _vault, Stages = StageKind.Any }, Sight.Shown)] : Projects.Select(name => (new AccessPlace { Vault = _vault, Project = ProjectId(name) }, Sight.Shown)),
            .. Kinds.Select(kind => (new AccessPlace { Vault = _vault, Outside = kind }, Sight.Shown)),
            .. HasFolder ? [(new AccessPlace { Vault = _vault, Folder = _outer }, Sight.Shown)] : (IEnumerable<(AccessPlace, Sight)>)[],
        ];

        internal ScopeKept Kept => new(
            [.. Written.Where(each => each.Sight == Sight.Shown && each.Place.Outside is null).Select(each => each.Place)],
            [.. Enum.GetValues<ItemKind>().Where(type => type != ItemKind.SshKey && Kinds.Contains(OutsideKinds.Of(type)))],
            Kinds.Contains(OutsideKind.PrivateKeys));

        internal static Found Any(Random random) => new(
            random.Next(3) == 0 ? [.. _projects.Where(_ => random.Next(2) == 0)] : null,
            [.. Enum.GetValues<OutsideKind>().Where(_ => random.Next(2) == 0)],
            random.Next(3) == 0);
    }

    private static OutsideKind KindOf(Asked request) => request.Kind.Type == FieldType.PrivateKey ? OutsideKind.PrivateKeys
        : request.In.Kind switch { ItemKind.Card => OutsideKind.Cards, ItemKind.Database => OutsideKind.Others, _ => OutsideKind.Logins };

    // What each sentence was given for, and what each asker finds now: its own where it has any, or else what all agents do.
    private static Dictionary<string, Found> _given = [];
    private static (Found All, Found? Claude) _now = (new(null, [], false), null);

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
            _now = (Found.Any(random), random.Next(2) == 0 ? Found.Any(random) : null);
            _given = Enumerable.Range(0, 7).ToDictionary(number => $"s{number}", _ => Found.Any(random));
            List<AccessSentence> written = [.. Enumerable.Range(0, random.Next(1, 7)).Select(number => (AccessSentence)map.Said(Any(random, $"s{number}"), _vault)).Select(said => said.Answer == AccessRule.Allow && said.Place.IsWide ? said with { Kept = _given[said.Id].Kept } : said)];
            IReadOnlyList<SightSentence> seen =
            [
                .. AccessSentences.Defaults.Seen,
                .. _now.All.Written.Select((each, at) => new SightSentence($"all{at}", Who.AllAgents, each.Place, each.Sight)),
                .. _now.Claude?.Written.Select((each, at) => new SightSentence($"own{at}", _agents[1], each.Place, each.Sight)) ?? [],
            ];
            var access = map.Follow(AccessMaps.Over([AccessMaps.Known(_vault)], []) with { Seen = seen, Reading = [new ReadingSentence("reading", Who.AllAgents, IsOn: true), .. _now.Claude is null ? [] : new[] { new ReadingSentence("own", _agents[1], IsOn: true) }], Access = [.. AccessSentences.Defaults.Access.Concat(written).OrderBy(_ => random.Next())] });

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
                        var now = Decide(map.Follow(access.Sentences with { Access = [.. AccessSentences.Defaults.Access, .. fewer] }), request);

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
        AccessPlace place = random.Next(12) switch
        {
            0 => AccessPlace.Everywhere,
            1 => new() { Vault = _vault },
            2 or 3 => new() { Vault = _vault, Project = ProjectId(_projects[random.Next(4)]) },
            4 => new() { Vault = _vault, Project = ProjectId("shop"), Stage = StageId("shop", random.Next(3) switch { 0 => "dev", 1 => "prod", _ => "prod-eu" }) },
            5 => new() { Stages = (StageKind)random.Next(4) },
            6 => new() { Vault = _vault, Folder = random.Next(2) == 0 ? _outer : _inner },
            7 or 8 => new() { Vault = _vault, Item = _items[random.Next(_items.Length)] },
            9 => new() { Vault = _vault, Outside = (OutsideKind)random.Next(5) },
            10 => new() { Vault = _vault, Outside = (OutsideKind)random.Next(5), Folder = random.Next(2) == 0 ? _outer : _inner },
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

        // An override leaves all agents' sentences behind, but for a never or an ask it names no place in.
        var weighed = own.Count == 0 ? speaking : [.. own, .. speaking.Where(fact => fact.Sentence.Who == Who.AllAgents && fact.Sentence.Answer != AccessRule.Allow && !own.Exists(mine => Inside(mine, fact, request, stage)))];
        // All agents' never holds against an override that doesn't name its place, whatever they are asked inside it.
        var last = weighed.Where(fact => !weighed.Exists(other => other != fact && Exacter(other, fact, request, stage) && !(own.Count > 0 && fact.Never && fact.Sentence.Who == Who.AllAgents && other.Sentence.Who == Who.AllAgents))).ToList();
        return last.Select(fact => fact.Sentence.Answer).MaxBy(Rank);
    }

    // A yes for a whole kind of place reaches what it was given for and is found still, and of all agents' nothing outside projects for one with a scope of its own.
    private static bool Reaches(AccessSentence sentence, Asked request, KeyStage? stage) =>
        sentence.Answer != AccessRule.Allow || !sentence.Place.IsWide || request.Who == Who.Terminals
        || ((request.Who == _agents[1] && _now.Claude is { } own ? own : _now.All).Shows(request, stage) && _given[sentence.Id].Shows(request, stage)
            && (stage is not null || sentence.Who != Who.AllAgents || request.Who != _agents[1] || _now.Claude is null));

    private static bool Speaks(AccessSentence sentence, Asked request, KeyStage? stage, AccessActions action) =>
        ((sentence.Who == Who.AllAgents && request.Who != Who.Terminals) || sentence.Who == request.Who)
        && sentence.Actions.HasFlag(action)
        && Reaches(sentence, request, stage)
        && (sentence.Place.Outside is not { } outside || (stage is null && outside == KindOf(request)))
        && (sentence.Kind == request.Kind || (sentence.Kind is null && (sentence.Answer != AccessRule.Allow || !request.Kind.NamedOnly)))
        && (sentence.Place.Item is null || sentence.Place.Item == request.In.Id)
        && (sentence.Place.Field is null || sentence.Place.Field.Name == request.Field)
        && (sentence.Place.Folder is null || request.In.Folders.Contains(sentence.Place.Folder))
        && (sentence.Place.Project is null || (stage is not null && sentence.Place.Project == ProjectId(stage.Project)))
        && (sentence.Place.Stage is null || (stage is not null && sentence.Place.Stage == StageId(stage.Project, stage.Stage)))
        && (sentence.Place.Stages is null || (sentence.Place.Stages == StageKind.None ? stage is null && (sentence.Answer != AccessRule.Allow || request.Who != Who.Terminals) : stage is not null && (sentence.Place.Stages == StageKind.Any || (sentence.Place.Stages == StageKind.Production) == stage.Stage.StartsWith("prod", StringComparison.Ordinal))));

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
            && (other.Outside is null || one.Outside == other.Outside)
            && (other.Folder is null || (one.Folder is not null && depths.IndexOf(one.Folder) <= depths.IndexOf(other.Folder)))
            && (other.Project is null || one.Project is not null)
            && (other.Stage is null || one.Stage is not null)
            && other.Stages switch
            {
                null => true,
                StageKind.Any => one.Project is not null || one.Stages is not null,
                StageKind.None => one.Outside is not null || one.Stages == StageKind.None,
                var each => one.Stage is not null || one.Stages == each,
            };
    }
}
