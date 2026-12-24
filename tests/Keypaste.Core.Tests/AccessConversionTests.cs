using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What the person blocked is still refused once their rules are sentences, asked of the shipped <see cref="Approval.ApproverHandler"/>, and no yes appears.</summary>
[Trait("Level", "Unit")]
public sealed class AccessConversionTests : IDisposable
{
    private const string _vault = "v1";
    private const string _field = "API_KEY";

    private static readonly string[] _named = ["claude-code", "codex", "never-mentioned"];
    private static readonly string[] _projects = ["shop", "blog", "unmentioned"];
    private static readonly EntryName[] _items = [new("env/dev", "STRIPE_KEY"), new("personal", "bank")];

    private readonly ApproverFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void GeneratedSettings_KeepEveryBlockAndGiveNoYes(int seed)
    {
        var random = new Random(seed);
        var (refused, asked) = (0, 0);

        for (var round = 0; round < 250; round++)
        {
            var rules = Generated(random);
            var converted = AccessConversion.Convert(rules, _vault);

            Assert.DoesNotContain(converted.Access, sentence => sentence.Answer == AccessRule.Allow);
            Assert.Equal(converted.Access.Count, converted.Access.Select(sentence => sentence.Id).Distinct().Count());
            Assert.Equal(converted.Access.Select(sentence => sentence.Id), AccessConversion.Convert(rules, _vault).Access.Select(sentence => sentence.Id));

            foreach (var vault in new[] { _vault, "v2" })
            {
                // Another vault has none of this one's rules.
                var today = vault == _vault ? rules : rules.Read([.. rules.Rules.Where(rule => !rule.ThisVault)], rules.Records, rules.RecordsFull, rules.Answers, rules.Picks);

                foreach (var (item, project, stage) in Places())
                {
                    _fixture.Source.Tagged[item] = project is null ? [] : [$"env:{project}:{stage}"];
                    var map = new AccessMap(vault, [], [new MappedItem(_fixture.Source.ItemId(item)!, item, _fixture.Source.Tagged[item], [])], new HashSet<string>());
                    var access = map.Follow(converted);

                    foreach (var (agent, type) in from agent in _named.Prepend(null) from type in RuledType.All.Where(kind => !kind.SetupKey) select (agent, type.Type))
                    {
                        var decided = today.Decide(agent, _fixture.Source.ItemId(item), _field, type, project is null ? [] : [project]);
                        AccessRule Now(AccessActions action) => access.Decide(map.Request(agent, action, _fixture.Source.ItemId(item)!, _field, new RuledType(type))!).Answer;

                        Assert.All(new[] { AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests }, action => Assert.NotEqual(AccessRule.Allow, Now(action)));

                        // A type's own default is not a Block the person set.
                        if (decided is { Rule: AccessRule.Block, Level: not RuleLevel.Default })
                        {
                            refused++;
                            Assert.All(new[] { AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests }, action => Assert.True(Now(action) == AccessRule.Block, $"{agent} gets {type} of {item} in {project}: {action} is {Now(action)} under {Written(rules)}"));
                        }
                        else
                        {
                            asked += Now(AccessActions.Read) == AccessRule.Ask ? 1 : 0;
                        }

                        if (agent is not null && today.RunFor(agent) == false)
                        {
                            Assert.Equal(AccessRule.Block, Now(AccessActions.Commands));
                        }
                    }
                }
            }
        }

        Assert.True(refused > 1000 && asked > 1000, $"{refused} refused, {asked} asked");
    }

    /// <summary>The owner's own answer to a request is what a Block is compared with, for each kind of Block.</summary>
    [Fact]
    public async Task WhatTheAppRefusesNow_IsRefusedAfter()
    {
        var item = _items[0];
        var id = _fixture.Source.ItemId(item)!;
        var secret = new RuledType(FieldType.Secret);
        _fixture.Source.Tagged[item] = ["env:shop"];
        AgentRules[] blocked =
        [
            AgentRules.Defaults.Setting(new TypeRule(secret, null, ThisVault: false, null, AccessRule.Ask), AccessRule.Block, confirmed: true),
            AgentRules.Defaults.Setting(new TypeRule(null, ApproverFixture.Agent, ThisVault: true, null, AccessRule.Ask), AccessRule.Block, confirmed: true),
            AgentRules.Defaults.Setting(new TypeRule(null, null, ThisVault: false, "shop", AccessRule.Ask), AccessRule.Block, confirmed: true),
            AgentRules.Defaults.Remembering(new RememberedAnswer(ApproverFixture.Agent, id, _field, AccessRule.Block), confirmed: true),
        ];

        foreach (var rules in blocked)
        {
            _fixture.Rules.Rules = rules;
            var reply = await _fixture.Handler.RequestAsync(
                new CredentialRequest { Entry = "env/dev/STRIPE_KEY", Field = _field, Reason = "to deploy", ClientName = "Claude", ClientLabel = ApproverFixture.Agent, Exposure = ["**"] },
                "conn-1",
                TestContext.Current.CancellationToken);
            Assert.Equal(AuditMethod.Blocked, reply.Method);

            var map = new AccessMap(_vault, [], [new MappedItem(id, item, ["env:shop"], [])], new HashSet<string>());
            var access = map.Follow(AccessConversion.Convert(rules, _vault));
            Assert.All(
                new[] { AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests },
                action => Assert.Equal(AccessRule.Block, access.Decide(map.Request(ApproverFixture.Agent, action, id, _field, secret)!).Answer));
        }
    }

    [Fact]
    public void WhatNobodyChose_StartsAsANewPersonsDoes()
    {
        var allowed = (AgentRules.Defaults with { EveryAgentRuns = true })
            .Setting(new TypeRule(new RuledType(FieldType.Secret), null, ThisVault: false, "shop", AccessRule.Ask), AccessRule.Allow, confirmed: true)
            .WithRun("codex", true)
            .Remembering(new RememberedAnswer("codex", "00000000000000000000000000000001", _field, AccessRule.Allow), confirmed: true);

        Assert.Equal(AccessSentences.Defaults.Access, AccessConversion.Convert(AgentRules.Defaults, _vault).Access);
        Assert.Equal(AccessSentences.Defaults.Access, AccessConversion.Convert(allowed, _vault).Access);
    }

    [Fact]
    public void AnAgentsOwnRunTurnedOff_StaysOffAndTakesNothingElse()
    {
        var item = _fixture.Source.ItemId(_items[0])!;
        var map = new AccessMap(_vault, [], [new MappedItem(item, _items[0], [], [])], new HashSet<string>());
        var access = map.Follow(AccessConversion.Convert((AgentRules.Defaults with { EveryAgentRuns = true }).WithRun("codex", false), _vault));
        AccessRule Now(string agent, AccessActions action) => access.Decide(map.Request(agent, action, item, _field, new RuledType(FieldType.Secret))!).Answer;

        Assert.Equal((AccessRule.Block, AccessRule.Ask, AccessRule.Ask), (Now("codex", AccessActions.Commands), Now("codex", AccessActions.WebRequests), Now("codex", AccessActions.Read)));
        Assert.Equal(AccessRule.Ask, Now("claude-code", AccessActions.Commands));
    }

    /// <summary>A kept pattern shows each field exactly where the pattern reached it.</summary>
    [Theory]
    [InlineData("personal/*")]
    [InlineData("tag:env:shop")]
    [InlineData("tag:env:*:dev")]
    public void ANarrowerPattern_ShowsWhatItReachedAndNoMore(string pattern)
    {
        Assert.True(EntryExposure.TryCreate([pattern], out var exposure, out var error), error);
        MappedItem[] items =
        [
            new("01", _items[1], [], []), new("02", _items[0], ["env:shop"], []), new("03", _items[0], ["env:shop:prod"], []),
            new("04", _items[0], ["env:blog"], []), new("05", new EntryName("personal/deep", "x"), ["env:blog:prod"], []),
        ];
        var map = new AccessMap(_vault, [], items, new HashSet<string>());
        var access = map.Follow(AccessSentences.Defaults with { Seen = [.. AccessSentences.Defaults.Seen, .. AccessConversion.Seen("codex", [pattern], [])] });

        Assert.All(items, item => Assert.All(new[] { _field, "password" }, field => Assert.Equal(
            exposure.Permits(item.Name, item.Tags, field) ? Sight.Shown : Sight.Unlisted,
            access.Sees(map.Request("codex", AccessActions.Read, item.Id, field, new RuledType(FieldType.Secret))!).Sight)));
        Assert.Contains(items, item => exposure.Permits(item.Name, item.Tags, _field));
    }

    [Fact]
    public void WhatAnAgentSees_IsKeptOnlyWhereItWasNarrowed()
    {
        Assert.Empty(AccessConversion.Seen("codex", [], []));
        Assert.Empty(AccessConversion.Seen("codex", ["**"], []));
        Assert.Empty(AccessConversion.Seen("codex", [EntryExposure.DefaultGlob], []));
        Assert.Throws<ArgumentException>(() => AccessConversion.Seen("codex", ["tag:nonsense"], []));

        var limited = AccessSentences.Defaults with { Seen = [.. AccessSentences.Defaults.Seen, .. AccessConversion.Seen("codex", ["**"], [_vault])] };
        Sight In(string vault)
        {
            var map = new AccessMap(vault, [], [new MappedItem("01", _items[0], ["env:shop"], [])], new HashSet<string>());
            return map.Follow(limited).Sees(map.Request("codex", AccessActions.Read, "01", _field, new RuledType(FieldType.Secret))!).Sight;
        }

        Assert.Equal((Sight.Shown, Sight.Unlisted), (In(_vault), In("v2")));
    }

    private static IEnumerable<(EntryName Item, string? Project, string Stage)> Places() =>
        from item in _items
        from place in _projects.SelectMany(project => new[] { ((string?)project, "dev"), (project, "prod") }).Prepend((null, "dev"))
        select (item, place.Item1, place.Item2);

    private AgentRules Generated(Random random)
    {
        var rules = AgentRules.Defaults with { EveryAgentRuns = random.Next(2) == 0 };
        RuledType?[] kinds = [null, new(FieldType.Secret), new(FieldType.Text), new(FieldType.PrivateKey), new(FieldType.OneTimeCode), new(FieldType.OneTimeCode, SetupKey: true)];

        for (var count = random.Next(5); count > 0; count--)
        {
            rules = rules.Setting(
                new TypeRule(
                    kinds[random.Next(kinds.Length)],
                    random.Next(2) == 0 ? null : _named[random.Next(2)],
                    ThisVault: random.Next(3) == 0,
                    random.Next(2) == 0 ? null : _projects[random.Next(2)],
                    AccessRule.Ask),
                (AccessRule)random.Next(3),
                confirmed: true);
        }

        if (random.Next(3) == 0)
        {
            rules = rules.WithRun(_named[random.Next(2)], random.Next(2) == 0);
        }

        return random.Next(3) == 0
            ? rules.Remembering(new RememberedAnswer(_named[random.Next(2)], _fixture.Source.ItemId(_items[0])!, _field, random.Next(2) == 0 ? AccessRule.Allow : AccessRule.Block), confirmed: true)
            : rules;
    }

    private static string Written(AgentRules rules) =>
        $"runs {rules.EveryAgentRuns}; {string.Join("; ", rules.Rules.Select(rule => $"{rule.Scope} = {rule.Rule}"))}; {string.Join("; ", rules.Answers)}";
}
