using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What saying one more thing does to every other request: nothing for another asker, and nothing at all once it ends.</summary>
[Trait("Level", "Integration")]
public sealed class AccessAnswerLifeTests
{
    private const string _vault = "v1";
    private const string _a = "0000000000000000000000000000000a";
    private const string _b = "0000000000000000000000000000000b";
    private const string _c = "0000000000000000000000000000000c";
    private const string _d = "0000000000000000000000000000000d";
    private static readonly string _folder = new('f', 32);
    private static readonly DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _later = _now.AddHours(2);
    private static readonly Who _claude = Who.Agent("claude-code");
    private static readonly Who _codex = Who.Agent("codex");
    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType _private = new(FieldType.PrivateKey);

    // KEY and OLD were there when each never was said, and NEW came since. D's tag and link disagree.
    private static readonly AccessMap _before = Map("KEY", "OLD");
    private static readonly AccessMap _map = Map("KEY", "OLD", "NEW");

    [Theory]
    [InlineData(501)]
    [InlineData(502)]
    [InlineData(503)]
    [InlineData(504)]
    public void Generated(int seed)
    {
        var random = new Random(seed);
        Dictionary<string, string> found = [];
        HashSet<string> tried = [];

        for (var round = 0; round < 600; round++)
        {
            List<AccessSentence> written = [.. Enumerable.Range(0, random.Next(1, 5)).Select(number => (AccessSentence)_before.Said(Any(random, $"{(char)random.Next('a', 'z')}{number}"), _vault))];
            var start = _map.Follow(AccessMaps.Over([AccessMaps.Known(_vault)], written).Shown());
            var added = Any(random, $"{(char)random.Next('a', 'z')}9");
            var isShort = random.Next(2) == 0;
            var after = _map.Follow(start.With(isShort ? added with { End = AccessEnd.At(_now.AddHours(1)) } : added));
            var renumbered = _map.Follow(start.Sentences with { Access = [.. start.Sentences.Access.Select(held => held.IsDefault ? held : held with { Id = $"{(char)('z' - (held.Id[0] - 'a'))}{held.Id[1]}" })] });

            foreach (var who in new[] { _claude, _codex, Who.AllAgents, Who.Terminals })
            {
                foreach (var item in new[] { _a, _b, _c, _d })
                {
                    foreach (var field in new[] { "KEY", "OLD", "NEW", "password" })
                    {
                        foreach (var kind in new[] { _secret, _private })
                        {
                            var action = random.Next(4) switch { 0 => AccessActions.Commands, 1 => AccessActions.WebRequests, 2 => AccessActions.Edit, _ => AccessActions.Read };
                            AccessRule Of(LinkedAccess access, DateTimeOffset at) => access.Request(who, action, item, field, kind)!.Decide(at).Answer;
                            var was = Of(start, _now);
                            Check("the IDs matter", was, Of(renumbered, _now), holds: was == Of(renumbered, _now));

                            if (isShort)
                            {
                                // A yes with an end takes the place of a lasting one, so what that gave asks then.
                                Check("not as before once it ended", was, Of(after, _later), holds: was == Of(after, _later) || (added.Answer == AccessRule.Allow && was == AccessRule.Allow));
                            }

                            if (!added.Who.Includes(who))
                            {
                                Check("another asker's answer changed", was, Of(after, _now), holds: was == Of(after, _now));
                            }

                            if (who != Who.AllAgents && field != "password")
                            {
                                var yes = new AccessSentence("yes", who, action, Field(item, field), kind, AccessRule.Allow);
                                var now = Of(_map.Follow(start.With(yes)), _now);
                                Check("a yes for the field itself doesn't take effect", was, now, holds: now == AccessRule.Allow);
                            }

                            void Check(string rule, AccessRule from, AccessRule to, bool holds)
                            {
                                tried.Add(rule);

                                if (!holds)
                                {
                                    found.TryAdd(rule, $"{who.Kind} {who.Name} {action} {item[^1]}.{field} {kind.Token}: {from}->{to} | {string.Join(" | ", written.Select(Told))} || + {Told(added)} short={isShort}");
                                }
                            }
                        }
                    }
                }
            }
        }

        Assert.Equal(4, tried.Count);
        Assert.True(found.Count == 0, $"seed {seed}\n" + string.Join('\n', found.Select(each => $"Expected: {each.Key}: {each.Value}")));
    }

    private static string Told(AccessSentence each) =>
        $"{each.Id} {each.Who.Kind} {each.Who.Name} {each.Answer} {each.Actions} {each.Kind?.Token} sight={each.Place.InSight} v={each.Place.Vault} p={each.Place.Project}/{each.Place.Stage} {each.Place.Stages} f={each.Place.Folder?[..1]} i={each.Place.Item?[^1..]}.{each.Place.Field?.Name}";

    private static AccessSentence Any(Random random, string id)
    {
        AccessPlace place = random.Next(10) switch
        {
            0 => AccessPlace.Everywhere,
            1 => new() { Vault = _vault },
            2 => new() { InSight = true },
            3 => new() { Vault = _vault, Project = "p" },
            4 => new() { Vault = _vault, Project = "p", Stage = random.Next(2) == 0 ? "p-dev" : "p-prod" },
            5 => new() { Stages = (StageKind)random.Next(3) },
            6 => new() { Vault = _vault, Folder = _folder },
            7 => new() { Vault = _vault, Item = random.Next(2) == 0 ? _a : _d },
            _ => Field(random.Next(2) == 0 ? _a : _d, random.Next(3) switch { 0 => "KEY", 1 => "OLD", _ => "NEW" }),
        };
        var actions = random.Next(3) switch { 0 => AccessActions.Read, 1 => AccessActions.Read | AccessActions.Use, _ => (AccessActions)random.Next(1, 256) };
        return new AccessSentence(id, random.Next(4) switch { 0 => Who.AllAgents, 1 => _codex, 2 => Who.Terminals, _ => _claude }, actions, place, random.Next(4) == 0 ? (random.Next(2) == 0 ? _secret : _private) : null, (AccessRule)random.Next(3));
    }

    private static AccessPlace Field(string item, string field) => new() { Vault = _vault, Item = item, Field = field };

    private static AccessMap Map(params string[] fields)
    {
        IReadOnlyList<RequestSubject> subjects = [.. fields.Select(RequestSubject.OfField)];
        MappedItem Item(string id, params string[] tags) => new(id, new EntryName("services", id), tags, id == _c ? [_folder] : []) { Subjects = subjects };
        ProjectRecord[] records = [new("p", "shop", [new ProjectStageId("p-dev", "dev"), new ProjectStageId("p-prod", "prod")], []), new("q", "blog", [new ProjectStageId("q-dev", "dev")], [])];
        var doubted = Item(_d, "env:shop") with { Held = new IdentifiedItem(_d, ["env:shop"], new ItemIdentity(_d, 1, [new ItemLink("q", "q-dev", "env:blog", LinkState.Member)])) };
        return AccessMaps.Of(_vault, records, [Item(_a, "env:shop"), Item(_b, "env:shop", "env:shop:prod"), Item(_c), doubted], _folder);
    }
}
