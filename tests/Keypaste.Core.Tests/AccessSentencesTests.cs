using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which sentence decides, by the cases the design gives and by properties every generated set keeps.</summary>
[Trait("Level", "Unit")]
public sealed class AccessSentencesTests
{
    private const string _claude = "claude-code";
    private const string _vault = "v1";
    private const string _item = "00000000000000000000000000000001";

    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType _private = new(FieldType.PrivateKey);
    private static readonly RuledType _code = new(FieldType.OneTimeCode);
    private static readonly RuledType _setupKey = new(FieldType.OneTimeCode, SetupKey: true);
    private static readonly KeyStage _dev = new("shopfront", "dev", IsMarked: false);
    private static readonly KeyStage _prod = new("shopfront", "prod", IsMarked: true);
    private static readonly AccessPlace _shopfront = new() { Project = "shopfront" };
    private static readonly AccessPlace _everywhere = AccessPlace.Everywhere;

    [Fact]
    public void AnAgentsOwnSentence_BeatsAllAgents()
    {
        AccessSentence[] free = [new(null, AccessActions.Use, _shopfront with { Stage = "dev" }, null, AccessRule.Allow), new(_claude, AccessActions.Use, _everywhere, null, AccessRule.Ask)];
        AccessSentence[] shut = [free[0], new(_claude, AccessActions.Use, _everywhere, null, AccessRule.Block)];

        Assert.Equal(AccessRule.Ask, Decide(free, _claude, _secret, _dev));
        Assert.Equal(AccessRule.Allow, Decide(free, "codex", _secret, _dev));
        Assert.Equal(AccessRule.Block, Decide(shut, _claude, _secret, _dev));
    }

    [Fact]
    public void ANeverForAllAgents_HoldsUntilAnOverrideNamesTheSameThing()
    {
        var login = new AccessPlace { Item = _item };
        AccessSentence never = new(null, AccessActions.Use, login, null, AccessRule.Block);
        AccessSentence broad = new(_claude, AccessActions.Use, _everywhere, null, AccessRule.Allow);

        Assert.Equal(AccessRule.Block, Decide([never, broad], _claude, _secret));
        Assert.Equal(AccessRule.Allow, Decide([never, broad, broad with { Place = login }], _claude, _secret));
    }

    [Fact]
    public void ANeverForProduction_YieldsToAnOverrideNamingOneProjectsProduction()
    {
        AccessSentence never = new(null, AccessActions.Use, new AccessPlace { Production = true }, null, AccessRule.Block);
        AccessSentence mine = new(_claude, AccessActions.Use, _shopfront with { Stage = "prod" }, null, AccessRule.Allow);

        Assert.Equal(AccessRule.Allow, Decide([never, mine], _claude, _secret, _prod));
        Assert.Equal(AccessRule.Block, Decide([never, mine], "codex", _secret, _prod));
    }

    [Fact]
    public void WithoutAsking_ReachesProductionOnlyWhereItSaysSo()
    {
        AccessSentence project = new(null, AccessActions.Use, _shopfront, null, AccessRule.Allow);
        AccessSentence production = project with { Place = _shopfront with { Production = true } };
        AccessSentence dev = project with { Place = _shopfront with { Stage = "dev" } };

        Assert.Equal(AccessRule.Allow, Decide([project], _claude, _secret, _dev));
        Assert.Equal(AccessRule.Ask, Decide([project], _claude, _secret, _prod));
        Assert.Equal(AccessRule.Allow, Decide([project, production], _claude, _secret, _prod));

        // A key used in both is a production key, whichever stage the agent names.
        Assert.Equal(AccessRule.Ask, Decide([dev], _claude, _secret, [_dev, _prod], _dev));
        Assert.Equal(AccessRule.Block, Decide([dev, new(_claude, AccessActions.Use, new AccessPlace { Production = true }, null, AccessRule.Block)], _claude, _secret, [_dev, _prod], _dev));
    }

    /// <summary>Two projects, or two stages, are never inside each other, even where one key is used in both.</summary>
    [Fact]
    public void ASentenceAboutOneProjectOrStage_NeverSetsAsideANeverAboutAnother()
    {
        var blog = new AccessPlace { Project = "blog" };
        var inBlog = new KeyStage("blog", "dev", IsMarked: false);
        AccessSentence never = new(null, AccessActions.Use, _shopfront, null, AccessRule.Block);
        AccessSentence mine = new(_claude, AccessActions.Use, blog, null, AccessRule.Allow);

        Assert.Equal(AccessRule.Block, Decide([never, mine], _claude, _secret, _dev, inBlog));
        Assert.Equal(AccessRule.Block, Decide([never with { Agent = _claude }, mine with { Place = blog with { Stage = "dev" } }], _claude, _secret, _dev, inBlog));
        Assert.Equal(
            AccessRule.Block,
            Decide([never with { Place = _shopfront with { Stage = "dev" } }, mine with { Place = _shopfront with { Stage = "prod" } }], _claude, _secret, _dev, _prod));
    }

    [Fact]
    public void OneProjectsProduction_IsNotAnothers()
    {
        AccessSentence mine = new(_claude, AccessActions.Use, _shopfront with { Production = true }, null, AccessRule.Allow);

        Assert.Equal(AccessRule.Ask, Decide([mine], _claude, _secret, _dev, new("blog", "prod", IsMarked: true)));
        Assert.Equal(AccessRule.Allow, Decide([mine], _claude, _secret, _prod));
    }

    [Fact]
    public void NamingAnotherStageTheKeyIsUsedIn_NeitherAvoidsAnAskNorSetsAsideANever()
    {
        var inBlog = new KeyStage("blog", "dev", IsMarked: false);
        AccessSentence ask = new(_claude, AccessActions.Use, _shopfront with { Stage = "dev" }, null, AccessRule.Ask);
        AccessSentence everything = new(_claude, AccessActions.Use, _everywhere, null, AccessRule.Allow);

        Assert.Equal(AccessRule.Ask, Decide([everything, ask], _claude, _secret, [_dev, inBlog], inBlog));
        Assert.Equal(AccessRule.Block, Decide([everything with { Answer = AccessRule.Block }, ask], _claude, _secret, [_dev, inBlog], inBlog));
        Assert.Equal(AccessRule.Ask, Decide([everything with { Answer = AccessRule.Block }, ask], _claude, _secret, [_dev, inBlog], _dev));
    }

    [Fact]
    public void AStageMarkedLater_LeavesASentenceThatDidNotNameIt()
    {
        AccessSentence project = new(null, AccessActions.Use, _shopfront, null, AccessRule.Allow);
        var live = new KeyStage("shopfront", "live", IsMarked: false);

        Assert.Equal(AccessRule.Allow, Decide([project], _claude, _secret, live));
        Assert.Equal(AccessRule.Ask, Decide([project], _claude, _secret, live with { IsMarked = true }));
    }

    /// <summary>An Always allow given for a one-time code would otherwise hand over the key every later code is made from.</summary>
    [Fact]
    public void AnAnswerForOneField_NeverReachesItsSetupKeyOrAPrivateKey()
    {
        AccessSentence field = new(_claude, AccessActions.Read, new AccessPlace { Item = _item, Field = "code" }, null, AccessRule.Allow);

        Assert.Equal(AccessRule.Allow, Decide([field], _claude, _code, AccessActions.Read));
        Assert.Equal(AccessRule.Block, Decide([field], _claude, _setupKey, AccessActions.Read));
        Assert.Equal(AccessRule.Block, Decide([field], _claude, _private, AccessActions.Read));
        Assert.Equal(AccessRule.Allow, Decide([field, field with { Kind = _private }], _claude, _private, AccessActions.Read));
    }

    [Fact]
    public void ANeverForEverything_CoversPrivateKeys_AndAnAgentWithNoNameUsesNothing()
    {
        AccessSentence never = new(_claude, AccessActions.Use, _everywhere, null, AccessRule.Block);
        AccessSentence allowed = new(null, AccessActions.Use, _everywhere, _private, AccessRule.Allow);

        Assert.Equal(AccessRule.Block, Decide([never, allowed], _claude, _private));
        Assert.Equal(AccessRule.Allow, Decide([allowed], "codex", _private));
        Assert.Equal(AccessRule.Block, Decide([allowed], null, _private));
        Assert.Equal(AccessRule.Block, new AccessSentences([], []).Decide(Request(_claude, _secret, AccessActions.Read, [], null)));
    }

    [Fact]
    public void ForEveryGeneratedSet_OrderChangesNothing_AndAStricterSentenceNeverLoosens()
    {
        var random = new Random(20261224);
        RuledType?[] kinds = [null, _secret, _private];
        AccessPlace[] places =
        [
            _everywhere, _shopfront, _shopfront with { Stage = "dev" }, _shopfront with { Stage = "prod" }, _shopfront with { Production = true },
            new() { Production = true }, new() { Vault = _vault }, new() { Item = _item }, new() { Item = _item, Field = "code" }, new() { Project = "blog" }, new() { Project = "blog", Stage = "dev" },
        ];
        List<AccessRequest> requests =
        [
            .. from agent in new[] { _claude, "codex" }
               from kind in new[] { _secret, _private }
               from action in new[] { AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests }
               from stages in new KeyStage[][] { [], [_dev], [_prod], [_dev, _prod], [_dev, new("blog", "dev", IsMarked: false)], [_dev, new("blog", "prod", IsMarked: true)] }
               from asked in stages.Prepend(null)
               select Request(agent, kind, action, stages, asked),
        ];

        for (var round = 0; round < 3000; round++)
        {
            List<AccessSentence> written =
            [
                .. Enumerable.Range(0, random.Next(2, 5)).Select(_ => new AccessSentence(
                    random.Next(3) switch { 0 => null, 1 => _claude, _ => "codex" },
                    random.Next(3) switch { 0 => AccessActions.Read, 1 => AccessActions.Commands, _ => AccessActions.Use },
                    places[random.Next(places.Length)],
                    kinds[random.Next(kinds.Length)],
                    (AccessRule)random.Next(3))),
            ];
            var added = written[^1];

            foreach (var request in requests)
            {
                var answer = Over(written).Decide(request);
                Assert.Equal(answer, Over([.. written.AsEnumerable().Reverse()]).Decide(request));

                // Whichever stage was asked for, a production key needs a sentence that names production.
                if (answer == AccessRule.Allow && request.IsProduction)
                {
                    Assert.Contains(written, sentence => sentence.Answer == AccessRule.Allow && (sentence.Place.Production || sentence.Place.Stage == "prod"));
                }

                var before = Over([.. written.SkipLast(1)]).Decide(request);
                Assert.False(
                    DecidedRule.Strictness(added.Answer) >= DecidedRule.Strictness(before) && DecidedRule.Strictness(answer) < DecidedRule.Strictness(before),
                    $"adding {added} loosened {before} to {answer} for {request}");
            }
        }
    }

    private static AccessRule Decide(AccessSentence[] written, string? agent, RuledType kind, params KeyStage[] stages) =>
        Over(written).Decide(Request(agent, kind, AccessActions.Commands, stages, null));

    private static AccessRule Decide(AccessSentence[] written, string? agent, RuledType kind, KeyStage[] stages, KeyStage asked) =>
        Over(written).Decide(Request(agent, kind, AccessActions.Commands, stages, asked));

    private static AccessRule Decide(AccessSentence[] written, string? agent, RuledType kind, AccessActions action) =>
        Over(written).Decide(Request(agent, kind, action, [], null));

    private static AccessRequest Request(string? agent, RuledType kind, AccessActions action, KeyStage[] stages, KeyStage? asked) =>
        new(agent, action, _vault, _item, "code", kind, stages) { AskedIn = asked };

    /// <summary>The sentences over a new person's defaults: asked for everything, and never the kinds that don't leave.</summary>
    private static AccessSentences Over(IReadOnlyList<AccessSentence> written) => new(
        written,
        [
            new(null, AccessActions.Read | AccessActions.Use, AccessPlace.Everywhere, null, AccessRule.Ask),
            .. RuledType.All.Where(kind => kind.NamedOnly).SelectMany(kind => new AccessSentence[]
            {
                new(null, AccessActions.Read, AccessPlace.Everywhere, kind, AccessRule.Block),
                new(null, AccessActions.Use, AccessPlace.Everywhere, kind, AccessRule.Ask),
            }),
        ]);
}
