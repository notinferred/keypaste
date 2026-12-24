using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which sentence decides, by the cases the design gives and by properties every generated set keeps.</summary>
[Trait("Level", "Unit")]
public sealed class AccessSentencesTests
{
    private const string _claude = "claude-code";
    private const string _vault = "v1";
    private const string _key = "API_KEY";

    private const string _inDev = "00000000000000000000000000000001";
    private const string _inProd = "00000000000000000000000000000002";
    private const string _inBoth = "00000000000000000000000000000003";
    private const string _inTwoProjects = "00000000000000000000000000000004";
    private const string _login = "00000000000000000000000000000005";
    private const string _work = "0000000000000000000000000000000a";
    private const string _aws = "0000000000000000000000000000000b";

    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType _private = new(FieldType.PrivateKey);
    private static readonly RuledType _code = new(FieldType.OneTimeCode);
    private static readonly RuledType _setupKey = new(FieldType.OneTimeCode, SetupKey: true);
    private static readonly KeyStage _dev = new("shopfront", "dev");
    private static readonly KeyStage _prod = new("shopfront", "prod");
    private static readonly KeyStage _blog = new("blog", "dev");

    private static readonly AccessPlace _everywhere = AccessPlace.Everywhere;
    private static readonly AccessPlace _shopfront = new() { Vault = _vault, Project = "shopfront" };
    private static readonly AccessPlace _shopfrontDev = _shopfront with { Stage = "dev" };
    private static readonly AccessPlace _shopfrontProd = _shopfront with { Stage = "prod" };
    private static readonly AccessPlace _production = new() { Stages = StageKind.Production };
    private static readonly AccessPlace _bank = new() { Item = _login };

    private static readonly AccessActions[] _actions = [.. Enum.GetValues<AccessActions>().Where(action => int.PopCount((int)action) == 1)];

    private static readonly AccessMap _map = Map(
        Item(_inDev, "env/shopfront", "env:shopfront"),
        Item(_inProd, "env/shopfront", "env:shopfront:prod"),
        Item(_inBoth, "env/shopfront", "env:shopfront", "env:shopfront:prod"),
        Item(_inTwoProjects, "env/shopfront", "env:shopfront", "env:blog"),
        new MappedItem(_login, new EntryName("Work/AWS", "bank"), [], [_aws, _work]));

    /// <summary>The design's table of what the person wrote, a request and its answer.</summary>
    [Fact]
    public void TheDesignsTable_IsAnsweredAsItSays()
    {
        var never = Says(_claude, AccessActions.Use, _everywhere, AccessRule.Block);
        var devFree = Says(null, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var mineDevFree = Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var noProduction = Says(null, AccessActions.Use, _production, AccessRule.Block);

        Assert.Equal(AccessRule.Block, Decide([never, devFree], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([never, Says(null, AccessActions.Use, _everywhere, AccessRule.Allow, _private)], _inDev, _dev, _private));
        Assert.Equal(AccessRule.Allow, Decide([noProduction, Says(_claude, AccessActions.Use, _shopfrontProd, AccessRule.Allow)], _inProd, _prod));
        Assert.Equal(AccessRule.Ask, Decide([devFree, Says(_claude, AccessActions.Use, _everywhere, AccessRule.Ask)], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([Says(null, AccessActions.Use, _bank, AccessRule.Block), Says(_claude, AccessActions.Use, _everywhere, AccessRule.Allow)], _login));
        Assert.Equal(AccessRule.Allow, Decide([Says(null, AccessActions.Use, _shopfront, AccessRule.Allow)], _inProd, _prod));
        Assert.Equal(AccessRule.Allow, Decide([noProduction with { Agent = _claude }, mineDevFree], _inBoth, _dev));
        Assert.Equal(AccessRule.Ask, Decide([mineDevFree], _inDev, _dev, _private));
        Assert.Equal(AccessRule.Allow, Decide([mineDevFree, Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow, _private)], _inDev, _dev, _private));
    }

    [Fact]
    public void AYesForAProject_CoversProductionAndAStageAddedLater()
    {
        var free = Says(_claude, AccessActions.Use, _shopfront, AccessRule.Allow);
        var before = Map(Item(_inDev, "env/shopfront", "env:shopfront"));
        var kept = before.Follow(Over(free)).Sentences;
        var later = Map(Item(_inDev, "env/shopfront", "env:shopfront"), Item(_inProd, "env/shopfront", "env:shopfront:staging"), Item(_inBoth, "env/shopfront", "env:shopfront:prod-eu"));

        Assert.All(new[] { _inDev, _inProd, _inBoth }, item => Assert.Equal(AccessRule.Allow, later.Follow(kept).Decide(Ask(later, _claude, AccessActions.Commands, item, _secret)).Answer));
        Assert.Equal(AccessRule.Allow, Decide([Says(null, AccessActions.Use, new AccessPlace { Stages = StageKind.Any }, AccessRule.Allow)], _inProd, _prod));
        Assert.Equal(AccessRule.Allow, Decide([Says(null, AccessActions.Use, _everywhere, AccessRule.Allow)], _inProd, _prod));
    }

    [Fact]
    public void AKeyInDevAndProd_FollowsTheStageAskedForInBothDirections()
    {
        AccessSentence[] shutProd = [Says(_claude, AccessActions.Use, _shopfrontProd, AccessRule.Block), Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow)];
        AccessSentence[] shutDev = [Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Block), Says(_claude, AccessActions.Use, _shopfrontProd, AccessRule.Allow)];
        AccessSentence[] shutKind = [Says(null, AccessActions.Use, _production, AccessRule.Block), Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow)];

        Assert.Equal((AccessRule.Allow, AccessRule.Block), (Decide(shutProd, _inBoth, _dev), Decide(shutProd, _inBoth, _prod)));
        Assert.Equal((AccessRule.Block, AccessRule.Allow), (Decide(shutDev, _inBoth, _dev), Decide(shutDev, _inBoth, _prod)));
        Assert.Equal((AccessRule.Allow, AccessRule.Block), (Decide(shutKind, _inBoth, _dev), Decide(shutKind, _inBoth, _prod)));
    }

    [Fact]
    public void NoStageNamed_OrOneTheKeyIsNotIn_TakesTheStrictestOfEveryStageItIsIn()
    {
        var devFree = Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var staging = new KeyStage("shopfront", "staging");

        Assert.Equal(AccessRule.Ask, Decide([devFree], _inBoth));
        Assert.Equal(AccessRule.Ask, Decide([devFree], _inBoth, staging));
        Assert.Equal(AccessRule.Block, Decide([devFree, Says(null, AccessActions.Use, _shopfrontProd, AccessRule.Block)], _inBoth));
        Assert.Equal(AccessRule.Allow, Decide([devFree], _inDev));

        // A yes about a stage the key isn't in gives nothing for saying the stage's name.
        Assert.Equal(AccessRule.Ask, Decide([devFree], _inProd, _dev));
        Assert.Equal(AccessRule.Block, Decide([Says(null, AccessActions.Use, _shopfront, AccessRule.Block), Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Project = "blog" }, AccessRule.Allow)], _inTwoProjects));
        Assert.Equal(AccessRule.Allow, Decide([Says(null, AccessActions.Use, _shopfront, AccessRule.Block), Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Project = "blog" }, AccessRule.Allow)], _inTwoProjects, _blog));
    }

    [Fact]
    public void ANeverForAllAgents_HoldsUntilAnOverrideNamesTheSamePlaceOrOneInsideIt()
    {
        var never = Says(null, AccessActions.Use, _shopfront, AccessRule.Block);

        Assert.Equal(AccessRule.Block, Decide([never, Says(_claude, AccessActions.Use, _everywhere, AccessRule.Allow)], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([never, Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault }, AccessRule.Allow)], _inDev, _dev));
        Assert.Equal(AccessRule.Allow, Decide([never, Says(_claude, AccessActions.Use, _shopfront, AccessRule.Allow)], _inDev, _dev));
        Assert.Equal(AccessRule.Allow, Decide([never, Says(_claude, AccessActions.Use, new AccessPlace { Item = _inDev }, AccessRule.Allow)], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([never with { Kind = _private }, Says(_claude, AccessActions.Use, _shopfront, AccessRule.Allow)], _inDev, _dev, _private));
    }

    [Fact]
    public void MakingASecret_FollowsUsingThatStagesKeys_UnlessASentenceSaysOtherwise()
    {
        var devFree = Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var all = Says(null, AccessActions.Make, _everywhere, AccessRule.Allow);

        Assert.Equal((AccessRule.Allow, devFree.Id), Make([devFree], "env:shopfront"));
        Assert.Equal(AccessRule.Ask, Make([devFree], "env:shopfront:prod").Answer);
        Assert.Equal(AccessRule.Block, Make([devFree with { Answer = AccessRule.Block }], "env:shopfront").Answer);
        Assert.Equal(AccessRule.Ask, Make([devFree, Says(_claude, AccessActions.Make, _shopfrontDev, AccessRule.Ask)], "env:shopfront").Answer);
        Assert.Equal(AccessRule.Allow, Make([all], "env:shopfront:prod").Answer);

        // Allowed in commands alone, using the stage's keys still asks one way.
        Assert.Equal(AccessRule.Ask, Make([devFree with { Actions = AccessActions.Commands }], "env:shopfront").Answer);

        // An agent barred from using a place isn't let in by what all agents may make, and its own yes doesn't undo their never.
        Assert.Equal(AccessRule.Block, Make([all, devFree with { Answer = AccessRule.Block }], "env:shopfront").Answer);
        Assert.Equal(AccessRule.Block, Make([all with { Answer = AccessRule.Block }, devFree], "env:shopfront").Answer);
    }

    [Fact]
    public void EveryOtherAction_AsksUnlessASentenceNamesIt()
    {
        AccessSentence[] rest = [Says(_claude, AccessActions.Read | AccessActions.Use | AccessActions.Make, _everywhere, AccessRule.Allow)];
        AccessSentence[] edits = [Says(_claude, AccessActions.Edit | AccessActions.Save, _everywhere, AccessRule.Allow)];

        Assert.All(
            new[] { AccessActions.Save, AccessActions.Edit, AccessActions.Replace, AccessActions.DeleteForever },
            action => Assert.Equal(AccessRule.Ask, Decide(rest, _inDev, _dev, action: action)));
        Assert.Equal(AccessRule.Allow, Decide(edits, _inDev, _dev, action: AccessActions.Edit));
        Assert.All(new[] { AccessActions.Replace, AccessActions.DeleteForever }, action => Assert.Equal(AccessRule.Ask, Decide(edits, _inDev, _dev, action: action)));
        Assert.Equal(AccessRule.Allow, Decide([Says(_claude, AccessActions.DeleteForever, _everywhere, AccessRule.Allow)], _inDev, _dev, action: AccessActions.DeleteForever));
    }

    /// <summary>An Always allow given for a one-time code would otherwise hand over the key every later code is made from.</summary>
    [Fact]
    public void AnAnswerForOneField_NeverReachesItsSetupKeyOrAPrivateKey()
    {
        var field = Says(_claude, AccessActions.Read, new AccessPlace { Item = _inDev, Field = _key }, AccessRule.Allow);

        Assert.Equal(AccessRule.Allow, Decide([field], _inDev, _dev, _code, AccessActions.Read));
        Assert.Equal(AccessRule.Block, Decide([field], _inDev, _dev, _setupKey, AccessActions.Read));
        Assert.Equal(AccessRule.Block, Decide([field], _inDev, _dev, _private, AccessActions.Read));
        Assert.Equal(AccessRule.Allow, Decide([field, field with { Id = "named", Kind = _private }], _inDev, _dev, _private, AccessActions.Read));
    }

    /// <summary>Only a yes needs a private key, passkey or setup key named.</summary>
    [Fact]
    public void AnAskOrANeverOnEverything_CoversAPrivateKey_AndAYesDoesNot()
    {
        Assert.All(RuledType.All.Where(kind => kind.NamedOnly), kind => Assert.All(new[] { AccessActions.Read, AccessActions.Commands, AccessActions.WebRequests, AccessActions.Replace }, action =>
        {
            var free = Says(null, action, _everywhere, AccessRule.Allow, kind);
            var mine = Says(_claude, action, _everywhere, AccessRule.Ask);

            Assert.Equal(AccessRule.Allow, Decide([free], _inDev, _dev, kind, action));
            Assert.Equal(AccessRule.Ask, Decide([free, mine], _inDev, _dev, kind, action));
            Assert.Equal(AccessRule.Block, Decide([free, mine with { Answer = AccessRule.Block }], _inDev, _dev, kind, action));
            Assert.Equal(action == AccessActions.Read ? AccessRule.Block : AccessRule.Ask, Decide([mine with { Answer = AccessRule.Allow }], _inDev, _dev, kind, action));
        }));
    }

    [Fact]
    public void AFolder_CoversTheFoldersInsideIt_AndTheInnerOneIsMoreExact()
    {
        var work = Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Folder = _work.ToUpperInvariant() }, AccessRule.Block);
        var aws = Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Folder = _aws }, AccessRule.Allow);

        Assert.Equal(AccessRule.Block, Decide([work], _login));
        Assert.Equal(AccessRule.Allow, Decide([work, aws], _login));
        Assert.Equal(AccessRule.Block, Decide([work with { Answer = AccessRule.Allow }, aws with { Answer = AccessRule.Block }], _login));
        Assert.Equal(AccessRule.Ask, Decide([work], _inDev, _dev));
    }

    [Fact]
    public void APattern_CoversWhatItReachesNowAndLater()
    {
        var pattern = Says(_claude, AccessActions.Use, new AccessPlace { Pattern = "Work/**" }, AccessRule.Allow);
        var later = Map(new MappedItem(_inBoth, new EntryName("Work", "added later"), [], [_work]));

        Assert.Equal(AccessRule.Allow, Decide([pattern], _login));
        Assert.Equal(AccessRule.Ask, Decide([pattern], _inDev, _dev));
        Assert.Equal(AccessRule.Allow, later.Follow(Over(pattern)).Decide(Ask(later, _claude, AccessActions.Commands, _inBoth, _secret)).Answer);

        // One that can't be read forbids nothing it says, but nothing goes unasked past it.
        var unread = _map.Follow(Over(Says(null, AccessActions.Use, new AccessPlace { Pattern = "tag:nonsense" }, AccessRule.Block), Says(_claude, AccessActions.Use, _everywhere, AccessRule.Allow)));
        Assert.Equal(AccessRule.Ask, unread.Decide(Ask(_map, _claude, AccessActions.Commands, _inDev, _secret)).Answer);
        Assert.Equal(PlaceState.Unknown, Assert.Single(unread.Attention).State);
    }

    [Fact]
    public void WhatAnAgentSees_IsWhatWasShownAndNeverBlocksEveryAction()
    {
        var hidden = new SightSentence("hidden", null, _shopfrontProd, Sight.Never);
        var everything = new SightSentence("everything", _claude, _everywhere, Sight.Shown);
        var defaults = _map.Follow(AccessSentences.Defaults);
        var shut = _map.Follow(Over(Says(null, AccessActions.Use, new AccessPlace { Item = _inProd }, AccessRule.Allow)).With(hidden));

        Assert.Equal((Sight.Shown, "default-projects"), defaults.Sees(Ask(_map, _claude, AccessActions.Read, _inProd, _private)));
        Assert.Equal((Sight.Unlisted, null), defaults.Sees(Ask(_map, _claude, AccessActions.Read, _login, _secret)));
        Assert.Equal(Sight.Shown, _map.Follow(AccessSentences.Defaults.With(everything)).Sees(Ask(_map, _claude, AccessActions.Read, _login, _secret)).Sight);
        Assert.Equal(Sight.Unlisted, _map.Follow(AccessSentences.Defaults.With(everything)).Sees(Ask(_map, "codex", AccessActions.Read, _login, _secret)).Sight);

        // Hidden in production alone, a key also in dev is seen there and used there.
        Assert.Equal(Sight.Shown, shut.Sees(Ask(_map, _claude, AccessActions.Read, _inBoth, _secret)).Sight);
        Assert.Equal(AccessRule.Ask, shut.Decide(Ask(_map, _claude, AccessActions.Commands, _inBoth, _secret, _dev)).Answer);
        Assert.All(_actions, action => Assert.Equal(new AccessDecision(AccessRule.Block, "hidden"), shut.Decide(Ask(_map, _claude, action, _inProd, _secret))));
    }

    [Fact]
    public void SuggestingASetting_GoesByTheAgentsOwnChoiceThenAllAgents()
    {
        var all = new SuggestSentence("all", null, SuggestWhen.Never);
        var mine = new SuggestSentence("mine", _claude, SuggestWhen.Anytime);

        Assert.Equal((SuggestWhen.BroughtUp, null), _map.Follow(AccessSentences.Defaults).Suggests(_claude));
        Assert.Equal((SuggestWhen.Anytime, "mine"), _map.Follow(AccessSentences.Defaults with { Suggestions = [all, mine] }).Suggests(_claude));
        Assert.Equal((SuggestWhen.Never, "all"), _map.Follow(AccessSentences.Defaults with { Suggestions = [mine, all] }).Suggests("codex"));
    }

    [Fact]
    public void ADecision_SaysWhichSentenceDecided()
    {
        var free = Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var map = _map.Follow(Over(free));

        Assert.Equal(new AccessDecision(AccessRule.Allow, free.Id), map.Decide(Ask(_map, _claude, AccessActions.Commands, _inDev, _secret, _dev)));
        Assert.Equal(new AccessDecision(AccessRule.Ask, "default-ask"), map.Decide(Ask(_map, "codex", AccessActions.Commands, _inDev, _secret, _dev)));
        Assert.Equal(new AccessDecision(AccessRule.Block, null), _map.Follow(new AccessSentences([], [], [])).Decide(Ask(_map, _claude, AccessActions.Read, _inDev, _secret)));
        Assert.Equal(new AccessDecision(AccessRule.Block, null), map.Decide(Ask(_map, null, AccessActions.Commands, _inDev, _secret, _dev)));
        Assert.Equal(AccessRule.Ask, map.Decide([Ask(_map, _claude, AccessActions.Commands, _inDev, _secret, _dev), Ask(_map, _claude, AccessActions.Commands, _inDev, _private, _dev)]).Answer);
        Assert.Equal(AccessRule.Block, map.Decide([]).Answer);
    }

    [Fact]
    public void ARequestAboutAnotherVaultOrTwoActions_IsNotAnswered()
    {
        var access = _map.Follow(AccessSentences.Defaults);
        var request = Ask(_map, _claude, AccessActions.Read, _inDev, _secret);

        Assert.Throws<ArgumentException>(() => access.Decide(request with { Vault = "v2" }));
        Assert.Throws<ArgumentException>(() => access.Decide(request with { Action = AccessActions.Use }));
        Assert.Throws<ArgumentException>(() => _map.Follow(Over(Says(null, AccessActions.Use, new AccessPlace { Stage = "dev" }, AccessRule.Allow))));
    }

    [Fact]
    public void ANewSentence_ReplacesTheOldOneForTheSameThing()
    {
        var never = Says(_claude, AccessActions.Use, _shopfront, AccessRule.Block);
        var kept = _map.Follow(Over(never)).Sentences.With(Says(_claude, AccessActions.Commands, _shopfront, AccessRule.Allow));
        var access = _map.Follow(kept);

        Assert.Equal(AccessRule.Allow, access.Decide(Ask(_map, _claude, AccessActions.Commands, _inDev, _secret)).Answer);
        Assert.Equal(AccessRule.Block, access.Decide(Ask(_map, _claude, AccessActions.WebRequests, _inDev, _secret)).Answer);
        Assert.Equal(never.Id, access.Decide(Ask(_map, _claude, AccessActions.WebRequests, _inDev, _secret)).By);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void ForEveryGeneratedSet_OrderChangesNothing_AndAStricterSentenceNeverLoosens(int seed)
    {
        var random = new Random(seed);
        RuledType?[] kinds = [null, _secret, _private];
        AccessPlace[] places =
        [
            _everywhere, _shopfront, _shopfrontDev, _shopfrontProd, _production, new() { Stages = StageKind.Any }, new() { Stages = StageKind.Development },
            new() { Vault = _vault }, new() { Item = _inBoth }, new() { Item = _inBoth, Field = _key }, new() { Vault = _vault, Project = "blog" }, new() { Pattern = "env/**" },
            new() { Vault = _vault, Folder = _work }, new() { Project = "shopfront" },
        ];
        List<AccessRequest> requests =
        [
            .. from agent in new[] { _claude, "codex" }
               from kind in new[] { _secret, _private }
               from action in _actions
               from item in new[] { _inDev, _inProd, _inBoth, _inTwoProjects, _login }
               from asked in new[] { null, _dev, _prod, _blog }
               select Ask(_map, agent, action, item, kind, asked),
        ];
        var answers = new HashSet<(AccessActions, AccessRule)>();

        for (var round = 0; round < 150; round++)
        {
            List<AccessSentence> written =
            [
                .. Enumerable.Range(0, random.Next(2, 5)).Select(_ => Says(
                    random.Next(3) switch { 0 => null, 1 => _claude, _ => "codex" },
                    (AccessActions)random.Next(1, 256),
                    places[random.Next(places.Length)],
                    (AccessRule)random.Next(3),
                    kinds[random.Next(kinds.Length)])),
            ];
            var added = written[^1];
            var access = _map.Follow(Over([.. written]));
            var reversed = _map.Follow(new AccessSentences([.. Over([.. written]).Access.Reverse()], AccessSentences.Defaults.Seen, []));
            var without = _map.Follow(Over([.. written.SkipLast(1)]));

            foreach (var request in requests)
            {
                var decided = access.Decide(request);
                Assert.Equal(decided, reversed.Decide(request));
                answers.Add((request.Action, decided.Answer));

                if (decided.Answer == AccessRule.Allow)
                {
                    var by = written.Single(sentence => sentence.Id == decided.By);
                    Assert.True(by.Answer == AccessRule.Allow && (by.Kind == request.Kind || (by.Kind is null && !request.Kind.NamedOnly)), $"{by} let out {request}");
                    Assert.True((by.Actions & request.Action) != 0 || (request.Action == AccessActions.Make && (by.Actions & AccessActions.Use) != 0), $"{by} let out {request}");
                }

                // A sentence about making takes over from the one about using, so there it can loosen by saying less.
                if (request.Action != AccessActions.Make)
                {
                    var before = without.Decide(request).Answer;
                    Assert.False(
                        DecidedRule.Strictness(added.Answer) >= DecidedRule.Strictness(before) && DecidedRule.Strictness(decided.Answer) < DecidedRule.Strictness(before),
                        $"adding {added} loosened {before} to {decided} for {request}");
                }
            }
        }

        Assert.Equal(_actions.Length * 3, answers.Count);
    }

    private static AccessSentence Says(string? agent, AccessActions actions, AccessPlace place, AccessRule answer, RuledType? kind = null) =>
        new(AccessStatement.NewId(), agent, actions, place, kind, answer);

    private static AccessSentences Over(params AccessSentence[] written) => AccessSentences.Defaults with { Access = [.. AccessSentences.Defaults.Access, .. written] };

    private static MappedItem Item(string id, string group, params string[] tags) => new(id, new EntryName(group, id), tags, []);

    private static AccessMap Map(params MappedItem[] items) => new(_vault, [], items, new HashSet<string> { _work, _aws });

    private static AccessRequest Ask(AccessMap map, string? agent, AccessActions action, string item, RuledType kind, KeyStage? asked = null) =>
        map.Request(agent, action, item, _key, kind, asked)!;

    private static AccessRule Decide(AccessSentence[] written, string item, KeyStage? asked = null, RuledType? kind = null, AccessActions action = AccessActions.Commands) =>
        _map.Follow(Over(written)).Decide(Ask(_map, _claude, action, item, kind ?? _secret, asked)).Answer;

    private static (AccessRule Answer, string? By) Make(AccessSentence[] written, string tag)
    {
        var (answer, by) = _map.Follow(Over(written)).Decide(new AccessRequest(_claude, AccessActions.Make, _vault, null, _key, _secret) { Tags = [tag] });
        return (answer, by);
    }
}
