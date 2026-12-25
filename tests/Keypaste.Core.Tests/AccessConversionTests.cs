using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Projects;
using Keypaste.Core.Requests;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What is refused today is refused once the rules are sentences and what is released asks, by the shipped <see cref="Approval.ApproverHandler"/> and <see cref="AgentRules"/>.</summary>
[Trait("Level", "Unit")]
public sealed class AccessConversionTests : IDisposable
{
    private const string _vault = "v1";
    private const string _field = "API_KEY";

    private static readonly string[] _named = ["claude-code", "codex", "never-mentioned"];
    private static readonly string[] _projects = ["shop", "blog", "unmentioned"];
    private static readonly EntryName[] _items = [new("env/dev", "STRIPE_KEY"), new("personal", "bank")];

    private static readonly ProjectRecord[] _records =
        [.. _projects.Select((name, at) => new ProjectRecord($"project{at}", name, [new ProjectStageId($"dev{at}", "dev"), new ProjectStageId($"prod{at}", "prod")], []))];

    private readonly ApproverFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void GeneratedSettings_KeepWhatIsRefused_AskAboutTheRest_AndGiveNoYes(int seed)
    {
        var random = new Random(seed);
        var (refused, released) = (0, 0);

        for (var round = 0; round < 250; round++)
        {
            var rules = Generated(random);

            foreach (var kind in RuledType.All)
            {
                foreach (var vault in new[] { _vault, "v2" })
                {
                    // Another vault has none of this one's rules.
                    var today = vault == _vault ? rules : rules.Read([.. rules.Rules.Where(rule => !rule.ThisVault)], rules.Records, rules.RecordsFull, rules.Answers, rules.Picks);
                    var converted = AccessConversion.Convert(today, AccessMaps.Known(vault), Fields(kind), []);

                    Assert.DoesNotContain(converted.Access, sentence => sentence.Answer == AccessRule.Allow);
                    Assert.Equal(converted.Access.Count, converted.Access.Select(sentence => sentence.Id).Distinct().Count());
                    Assert.Equal(converted.Access.Select(Alone), AccessConversion.Convert(today, AccessMaps.Known(vault), Fields(kind), []).Access.Select(Alone));

                    foreach (var (item, project, stage) in Places())
                    {
                        var id = _fixture.Source.ItemId(item)!;
                        var map = AccessMaps.Of(vault, _records, [new MappedItem(id, item, project is null ? [] : [$"env:{project}:{stage}"], [])]);
                        var access = map.Follow(converted);

                        foreach (var agent in _named.Prepend(null))
                        {
                            // Today a request for a code is answered as one for its setup key where that may leave, so the key is asked about by itself.
                            if (kind.SetupKey && today.Answers.Any(answer => answer.Agent == agent && answer.Item == id))
                            {
                                continue;
                            }

                            IReadOnlyList<string> projects = project is null ? [] : [project];
                            var decided = kind.SetupKey ? today.ForTarget(kind, agent, projects) : today.Decide(agent, id, _field, kind.Type, projects);

                            if (decided.Target != kind)
                            {
                                continue;
                            }

                            foreach (var action in new[] { AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests })
                            {
                                var now = Ask(access, agent, action, id, kind);
                                var isOff = action == AccessActions.Commands && agent is not null && today.RunFor(agent) == false;

                                // Only reading keeps a type's own default: it is not a Block the person set.
                                var expected = isOff || (decided.Rule == AccessRule.Block && (decided.Level != RuleLevel.Default || action == AccessActions.Read)) ? AccessRule.Block : AccessRule.Ask;
                                Assert.True(now == expected, $"{agent} gets {kind.Token} of {item} in {project} of {vault}: {action} is {now}, not {expected}, under {Written(rules)}");
                            }

                            refused += decided is { Rule: AccessRule.Block, Level: not RuleLevel.Default } ? 1 : 0;
                            released += decided.Rule == AccessRule.Allow ? 1 : 0;
                        }
                    }
                }
            }
        }

        Assert.True(refused > 1000 && released > 1000, $"{refused} refused, {released} released");
    }

    /// <summary>Each Allow today's rules let win over a wider Block, and one they don't.</summary>
    [Fact]
    public void AnAllowThatWonOverABlock_AsksForThatAgent_AndNobodyElse()
    {
        var secret = new RuledType(FieldType.Secret);
        var item = _items[0];
        var id = _fixture.Source.ItemId(item)!;
        var map = AccessMaps.Of(_vault, _records, [new MappedItem(id, item, ["env:shop"], [])]);
        var block = new TypeRule(secret, null, ThisVault: false, null, AccessRule.Block);
        AccessRule Now(AgentRules rules, string agent, RuledType kind) =>
            Ask(map.Follow(AccessConversion.Convert(rules, AccessMaps.Known(_vault), Fields(kind), [])), agent, AccessActions.Read, id, kind);

        AgentRules[] won =
        [
            Set(block, new TypeRule(secret, "codex", ThisVault: false, null, AccessRule.Allow)),
            Set(block, new TypeRule(null, "codex", ThisVault: false, null, AccessRule.Allow)),
            Set(block, new TypeRule(secret, "codex", ThisVault: false, "shop", AccessRule.Allow)),
            Set(block with { Project = "shop" }, new TypeRule(secret, "codex", ThisVault: false, null, AccessRule.Allow)),
            Set(block).Remembering(new RememberedAnswer("codex", id, _field, AccessRule.Allow), confirmed: true),
        ];
        Assert.All(won, rules => Assert.Equal((AccessRule.Ask, AccessRule.Block), (Now(rules, "codex", secret), Now(rules, "claude-code", secret))));

        // An agent's Block won over an Allow for the project, and an Allow for every type never reached a private key.
        Assert.Equal(AccessRule.Block, Now(Set(block with { Agent = "codex" }, new TypeRule(secret, null, ThisVault: false, "shop", AccessRule.Allow)), "codex", secret));
        Assert.Equal(AccessRule.Block, Now(Set(block with { Type = null }, new TypeRule(null, "codex", ThisVault: false, null, AccessRule.Allow)), "codex", new RuledType(FieldType.PrivateKey)));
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

            var map = AccessMaps.Of(_vault, _records, [new MappedItem(id, item, ["env:shop"], [])]);
            var access = map.Follow(AccessConversion.Convert(rules, AccessMaps.Known(_vault), Fields(secret), []));
            Assert.All(
                new[] { AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests },
                action => Assert.Equal(AccessRule.Block, Ask(access, ApproverFixture.Agent, action, id, secret)));
        }
    }

    [Fact]
    public void WhatNobodyChose_StartsAsANewPersonsDoes()
    {
        var allowed = (AgentRules.Defaults with { EveryAgentRuns = true })
            .Setting(new TypeRule(new RuledType(FieldType.Secret), null, ThisVault: false, "shop", AccessRule.Ask), AccessRule.Allow, confirmed: true)
            .WithRun("codex", true)
            .Remembering(new RememberedAnswer("codex", "00000000000000000000000000000001", _field, AccessRule.Allow), confirmed: true);

        Assert.Equal(AccessSentences.Defaults.Access, AccessConversion.Convert(AgentRules.Defaults, AccessMaps.Known(_vault), Fields(new(FieldType.Secret)), []).Access);
        Assert.Equal(AccessSentences.Defaults.Access, AccessConversion.Convert(allowed, AccessMaps.Known(_vault), Fields(new(FieldType.Secret)), []).Access);
    }

    [Fact]
    public void AnAgentsOwnRunTurnedOff_StaysOffAndTakesNothingElse()
    {
        var item = _fixture.Source.ItemId(_items[0])!;
        var map = AccessMaps.Of(_vault, _records, [new MappedItem(item, _items[0], [], [])]);
        var access = map.Follow(AccessConversion.Convert((AgentRules.Defaults with { EveryAgentRuns = true }).WithRun("codex", false), AccessMaps.Known(_vault), Fields(new(FieldType.Secret)), []));
        AccessRule Now(string agent, AccessActions action) => Ask(access, agent, action, item, new RuledType(FieldType.Secret));

        Assert.Equal((AccessRule.Block, AccessRule.Ask, AccessRule.Ask), (Now("codex", AccessActions.Commands), Now("codex", AccessActions.WebRequests), Now("codex", AccessActions.Read)));
        Assert.Equal(AccessRule.Ask, Now("claude-code", AccessActions.Commands));
    }

    /// <summary>An agent that ran nothing runs nothing in a project whose rule asks either.</summary>
    [Fact]
    public void AnAgentsOwnRunTurnedOff_HoldsWhereARuleOfItsAsks()
    {
        var rules = Set(new TypeRule(null, null, ThisVault: false, null, AccessRule.Block), new TypeRule(new(FieldType.Secret), "codex", ThisVault: false, null, AccessRule.Ask)).WithRun("codex", false);
        var item = _fixture.Source.ItemId(_items[0])!;
        var access = AccessMaps.Of(_vault, _records, [new MappedItem(item, _items[0], [], [])]).Follow(AccessConversion.Convert(rules, AccessMaps.Known(_vault), Fields(new(FieldType.Secret)), []));

        Assert.Equal((AccessRule.Block, AccessRule.Ask), (Ask(access, "codex", AccessActions.Commands, item, new(FieldType.Secret)), Ask(access, "codex", AccessActions.Read, item, new(FieldType.Secret))));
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
        var map = AccessMaps.Of(_vault, _records, items);
        var access = map.Follow(AccessMaps.Over([AccessMaps.Known(_vault)], []) with { Seen = [.. AccessSentences.Defaults.Seen, .. AccessConversion.Seen("codex", [pattern], _vault, isReached: true)] });

        Assert.All(items, item => Assert.All(new[] { _field, "password" }, field => Assert.Equal(
            exposure.Permits(item.Name!, item.Tags, field) ? Sight.Shown : Sight.Unlisted,
            access.Request(Who.Agent("codex"), AccessActions.Read, item.Id, RequestSubject.OfField(field), new RuledType(FieldType.Secret))!.Sees(default).Sight)));
        Assert.Contains(items, item => exposure.Permits(item.Name!, item.Tags, _field));
    }

    [Fact]
    public void WhatAnAgentSees_IsKeptOnlyWhereItWasNarrowed()
    {
        Assert.Empty(AccessConversion.Seen("codex", [], _vault, isReached: true));
        Assert.Empty(AccessConversion.Seen("codex", ["**"], _vault, isReached: true));
        Assert.Empty(AccessConversion.Seen("codex", [EntryExposure.DefaultGlob], _vault, isReached: true));
        Assert.Throws<ArgumentException>(() => AccessConversion.Seen("codex", ["tag:nonsense"], _vault, isReached: true));

        var limited = AccessMaps.Over([AccessMaps.Known(_vault)], []) with { Seen = [.. AccessSentences.Defaults.Seen, .. AccessConversion.Seen("codex", ["**"], _vault, isReached: false)] };
        var access = AccessMaps.Of(_vault, _records, [new MappedItem("01", _items[0], ["env:shop"], [])]).Follow(limited);
        Sight Of(string agent) => access.Request(Who.Agent(agent), AccessActions.Read, "01", RequestSubject.OfField(_field), new RuledType(FieldType.Secret))!.Sees(default).Sight;

        Assert.Equal((Sight.Unlisted, Sight.Shown), (Of("codex"), Of("claude-code")));
    }

    /// <summary>A Block on a kind goes on holding for each field that was that kind, by its type then or by the one recorded for it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKeptBlockOnAType_HoldsForItsFields_WhateverTypeTheyGetLater(bool wasRecordedAs)
    {
        var (secret, text) = (new RuledType(FieldType.Secret), new RuledType(FieldType.Text));
        var id = _fixture.Source.ItemId(_items[0])!;
        var other = _fixture.Source.ItemId(_items[1])!;
        var rules = Set(new TypeRule(secret, null, ThisVault: false, null, AccessRule.Block)).Seeing(new Dictionary<string, FieldType> { [AgentRules.RecordKey(id, _field)] = FieldType.Secret });
        FieldKind[] fields = [new(id, RequestSubject.OfField(_field), wasRecordedAs ? text : secret), new(other, RequestSubject.OfField(_field), text)];
        var map = AccessMaps.Of(_vault, _records, [.. _items.Select(item => new MappedItem(_fixture.Source.ItemId(item)!, item, ["env:shop"], []))]);
        var access = map.Follow(AccessConversion.Convert(rules, AccessMaps.Known(_vault), fields, []));

        Assert.Equal(AccessRule.Block, Ask(access, "codex", AccessActions.Read, id, text));
        Assert.Equal(AccessRule.Ask, Ask(access, "codex", AccessActions.Read, other, text));
    }

    /// <summary>A sentence without its list, which two records compare as one object.</summary>
    private static AccessSentence Alone(AccessSentence sentence) => sentence with { OtherFields = [] };

    private FieldKind[] Fields(RuledType kind) => [.. _items.Select(item => new FieldKind(_fixture.Source.ItemId(item)!, RequestSubject.OfField(_field), kind))];

    private static AccessRule Ask(LinkedAccess access, string? agent, AccessActions action, string item, RuledType kind) =>
        access.Request(Who.Asking(agent), action, item, RequestSubject.OfField(_field), kind)!.Decide(default).Answer;

    private static AgentRules Set(params TypeRule[] rules) =>
        rules.Aggregate(AgentRules.Defaults, (held, rule) => held.Setting(rule, rule.Rule, confirmed: true));

    private static IEnumerable<(EntryName Item, string? Project, string Stage)> Places() =>
        from item in _items
        from place in _projects.SelectMany(project => new[] { ((string?)project, "dev"), (project, "prod") }).Prepend((null, "dev"))
        select (item, place.Item1, place.Item2);

    private AgentRules Generated(Random random)
    {
        var rules = AgentRules.Defaults with { EveryAgentRuns = random.Next(2) == 0 };
        RuledType?[] kinds = [null, new(FieldType.Secret), new(FieldType.Text), new(FieldType.PrivateKey), new(FieldType.OneTimeCode), new(FieldType.OneTimeCode, SetupKey: true)];

        for (var count = random.Next(7); count > 0; count--)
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
