using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Which sentence decides, by the cases the design gives and by properties every generated set keeps.</summary>
[Trait("Level", "Unit")]
public sealed class AccessSentencesTests
{
    private const string _vault = "v1";
    private const string _key = "API_KEY";

    private const string _inDev = "00000000000000000000000000000001";
    private const string _inProd = "00000000000000000000000000000002";
    private const string _inBoth = "00000000000000000000000000000003";
    private const string _inTwoProjects = "00000000000000000000000000000004";
    private const string _login = "00000000000000000000000000000005";
    private const string _work = "0000000000000000000000000000000a";
    private const string _aws = "0000000000000000000000000000000b";

    private static readonly DateTimeOffset _now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly Who _all = Who.AllAgents;
    private static readonly Who _claude = Who.Agent("claude-code");
    private static readonly Who _codex = Who.Agent("codex");
    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType _private = new(FieldType.PrivateKey);
    private static readonly RuledType _code = new(FieldType.OneTimeCode);
    private static readonly RuledType _setupKey = new(FieldType.OneTimeCode, SetupKey: true);
    private static readonly KeyStage _dev = new("shopfront", "dev");
    private static readonly KeyStage _prod = new("shopfront", "prod");
    private static readonly KeyStage _blog = new("blog", "dev");

    private static readonly ProjectRecord[] _records =
    [
        new("shopfrnt", "shopfront", [.. new[] { "dev", "prod", "staging", "prod-eu", "live" }.Select((stage, at) => new ProjectStageId($"stage{at}", stage))], []),
        new("blogblog", "blog", [new ProjectStageId("stage9", "dev")], []),
    ];

    private static readonly AccessPlace _everywhere = AccessPlace.Everywhere;
    private static readonly AccessPlace _shopfront = new() { Vault = _vault, Project = "shopfrnt" };
    private static readonly AccessPlace _shopfrontDev = _shopfront with { Stage = "stage0" };
    private static readonly AccessPlace _shopfrontProd = _shopfront with { Stage = "stage1" };
    private static readonly AccessPlace _production = new() { Stages = StageKind.Production };
    private static readonly AccessPlace _inSight = new() { InSight = true };
    private static readonly AccessPlace _bank = new() { Vault = _vault, Item = _login };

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
        var devFree = Says(_all, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var mineDevFree = Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var noProduction = Says(_all, AccessActions.Use, _production, AccessRule.Block);

        Assert.Equal(AccessRule.Block, Decide([never, devFree], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([never, Says(_all, AccessActions.Use, _everywhere, AccessRule.Allow, _private)], _inDev, _dev, _private));
        Assert.Equal(AccessRule.Allow, Decide([noProduction, Says(_claude, AccessActions.Use, _shopfrontProd, AccessRule.Allow)], _inProd, _prod));
        Assert.Equal(AccessRule.Ask, Decide([devFree, Says(_claude, AccessActions.Use, _everywhere, AccessRule.Ask)], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([Says(_all, AccessActions.Use, _bank, AccessRule.Block), Says(_claude, AccessActions.Use, _everywhere, AccessRule.Allow)], _login));
        Assert.Equal(AccessRule.Allow, Decide([Says(_all, AccessActions.Use, _shopfront, AccessRule.Allow)], _inProd, _prod));
        Assert.Equal(AccessRule.Allow, Decide([noProduction with { Who = _claude }, mineDevFree], _inBoth, _dev));
        Assert.Equal(AccessRule.Ask, Decide([mineDevFree], _inDev, _dev, _private));
        Assert.Equal(AccessRule.Allow, Decide([mineDevFree, Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow, _private)], _inDev, _dev, _private));
    }

    /// <summary>One sentence about several actions means what one for each would, so how much else a sentence covers never decides.</summary>
    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    public void OneSentenceAboutSeveralActions_MeansWhatOneForEachMeans(int seed)
    {
        var random = new Random(seed);
        AccessPlace[] places = [_everywhere, _inSight, new() { Vault = _vault }, _shopfront, _shopfrontDev, _production, new() { Stages = StageKind.Development }, new() { Stages = StageKind.None }, new() { Vault = _vault, Item = _inDev }, new() { Vault = _vault, Folder = _work }];
        RuledType?[] kinds = [null, null, _secret, _private];

        for (var round = 0; round < 1500; round++)
        {
            List<AccessSentence> said = [.. Enumerable.Range(0, random.Next(2, 5)).Select(_ => Says(random.Next(3) == 0 ? _all : _claude, (AccessActions)random.Next(1, 256), places[random.Next(places.Length)], (AccessRule)random.Next(3), kinds[random.Next(kinds.Length)]))];
            var whole = _map.Follow(Over([.. said]));
            var split = _map.Follow(Over([.. said.SelectMany(one => _actions.Where(action => (one.Actions & action) != 0).Select(action => one with { Id = AccessStatement.NewId(), Actions = action }))]));

            foreach (var (action, item, kind) in from action in _actions from item in new[] { _inDev, _inProd, _login } from kind in new[] { _secret, _private } select (action, item, kind))
            {
                Assert.True(Ask(whole, _claude, action, item, kind).Answer == Ask(split, _claude, action, item, kind).Answer, $"{action} of {kind.Token} in {item}: {string.Join(" | ", said)}");
            }
        }
    }

    [Fact]
    public void ReadingAndUsingOneItem_BeatsAWiderSentenceAboutUsing()
    {
        var item = Says(_claude, AccessActions.Read | AccessActions.Use, new AccessPlace { Vault = _vault, Item = _inDev }, AccessRule.Allow);
        Assert.Equal(AccessRule.Allow, Decide([item, Says(_claude, AccessActions.Use, _production, AccessRule.Block), Says(_claude, AccessActions.Use, new AccessPlace { Stages = StageKind.Development }, AccessRule.Block)], _inDev, _dev));
        Assert.Equal(AccessRule.Allow, Decide([item, Says(_claude, AccessActions.Commands, _everywhere, AccessRule.Block)], _inDev, _dev));
    }

    /// <summary>What is in no project has answers of its own, which reach no stage, and a kind of item, or an item in it, is more exact.</summary>
    [Fact]
    public void WhatIsInNoProject_IsAPlaceOfItsOwn()
    {
        var never = Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Stages = StageKind.None }, AccessRule.Block);
        var free = never with { Id = "free", Answer = AccessRule.Allow };

        Assert.Equal((AccessRule.Block, AccessRule.Ask), (Decide([never], _login), Decide([free], _login)));

        // A yes reaches only what the agent can see.
        Assert.Equal(AccessRule.Allow, Ask(_map.Follow(With(Over(free), new SightSentence("shown", _all, _bank, Sight.Shown))), _claude, AccessActions.Commands, _login, _secret).Answer);
        Assert.All(new[] { never, free }, sentence => Assert.All(new[] { _inDev, _inProd, _inBoth }, item => Assert.Equal(AccessRule.Ask, Decide([sentence], item))));
        Assert.Equal(AccessRule.Block, Decide([never, Says(_claude, AccessActions.Use, _everywhere, AccessRule.Allow)], _login));
        // A folder can hold what is in a project too, so the two only overlap and the stricter holds.
        Assert.Equal(AccessRule.Block, Decide([never, Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Folder = _work }, AccessRule.Allow)], _login));
        Assert.Equal(AccessRule.Allow, Decide([never, Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Folder = _work, Outside = OutsideKind.Logins }, AccessRule.Allow)], _login));
        Assert.Equal(AccessRule.Allow, Decide([never, Says(_claude, AccessActions.Use, _bank, AccessRule.Allow)], _login));
        Assert.Equal(AccessRule.Block, Decide([Says(_all, AccessActions.Use, _bank, AccessRule.Block), free], _login));
    }

    [Fact]
    public void AnAskThatNamesNoKind_LiftsNoNeverOnAPrivateKey()
    {
        Assert.All(RuledType.All.Where(kind => kind.NamedOnly), kind =>
        {
            Assert.Equal(AccessRule.Block, Decide([Says(_claude, AccessActions.Read, _shopfrontDev, AccessRule.Ask)], _inDev, _dev, kind, AccessActions.Read));
            Assert.Equal(AccessRule.Ask, Decide([Says(_claude, AccessActions.Read, _shopfrontDev, AccessRule.Ask, kind)], _inDev, _dev, kind, AccessActions.Read));
            Assert.Equal(AccessRule.Block, Decide([Says(_claude, AccessActions.Use, _everywhere, AccessRule.Block), Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Ask)], _inDev, _dev, kind));
        });
    }

    [Fact]
    public void AYesForAProject_CoversProductionAndAStageAddedLater()
    {
        var free = Says(_claude, AccessActions.Use, _shopfront, AccessRule.Allow);
        var before = Map(Item(_inDev, "env/shopfront", "env:shopfront"));
        var kept = before.Follow(Over(free)).Sentences;
        var later = Map(Item(_inDev, "env/shopfront", "env:shopfront"), Item(_inProd, "env/shopfront", "env:shopfront:staging"), Item(_inBoth, "env/shopfront", "env:shopfront:prod-eu"));

        Assert.All(new[] { _inDev, _inProd, _inBoth }, item => Assert.Equal(AccessRule.Allow, Ask(later.Follow(kept), _claude, AccessActions.Commands, item, _secret).Answer));
        Assert.Equal(AccessRule.Allow, Decide([Says(_all, AccessActions.Use, new AccessPlace { Stages = StageKind.Any }, AccessRule.Allow)], _inProd, _prod));
        Assert.Equal(AccessRule.Allow, Decide([Says(_all, AccessActions.Use, _everywhere, AccessRule.Allow)], _inProd, _prod));
    }

    [Fact]
    public void AKeyInDevAndProd_FollowsTheStageAskedForInBothDirections()
    {
        AccessSentence[] shutProd = [Says(_claude, AccessActions.Use, _shopfrontProd, AccessRule.Block), Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow)];
        AccessSentence[] shutDev = [Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Block), Says(_claude, AccessActions.Use, _shopfrontProd, AccessRule.Allow)];
        AccessSentence[] shutKind = [Says(_all, AccessActions.Use, _production, AccessRule.Block), Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow)];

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
        Assert.Equal(AccessRule.Block, Decide([devFree, Says(_all, AccessActions.Use, _shopfrontProd, AccessRule.Block)], _inBoth));
        Assert.Equal(AccessRule.Allow, Decide([devFree], _inDev));

        // A yes about a stage the key isn't in gives nothing for saying the stage's name.
        Assert.Equal(AccessRule.Ask, Decide([devFree], _inProd, _dev));
        Assert.Equal(AccessRule.Block, Decide([Says(_all, AccessActions.Use, _shopfront, AccessRule.Block), Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Project = "blogblog" }, AccessRule.Allow)], _inTwoProjects));
        Assert.Equal(AccessRule.Allow, Decide([Says(_all, AccessActions.Use, _shopfront, AccessRule.Block), Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Project = "blogblog" }, AccessRule.Allow)], _inTwoProjects, _blog));
    }

    [Fact]
    public void ANeverForAllAgents_HoldsUntilAnOverrideNamesTheSamePlaceOrOneInsideIt()
    {
        var never = Says(_all, AccessActions.Use, _shopfront, AccessRule.Block);

        Assert.Equal(AccessRule.Block, Decide([never, Says(_claude, AccessActions.Use, _everywhere, AccessRule.Allow)], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([never, Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault }, AccessRule.Allow)], _inDev, _dev));
        Assert.Equal(AccessRule.Allow, Decide([never, Says(_claude, AccessActions.Use, _shopfront, AccessRule.Allow)], _inDev, _dev));
        Assert.Equal(AccessRule.Allow, Decide([never, Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Item = _inDev }, AccessRule.Allow)], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([never with { Kind = _private }, Says(_claude, AccessActions.Use, _shopfront, AccessRule.Allow)], _inDev, _dev, _private));
    }

    /// <summary>No screen says a yes covers making or replacing secrets, so a request for either asks where the sentences allow it, and a never stays one.</summary>
    [Theory]
    [InlineData(AccessActions.Make)]
    [InlineData(AccessActions.Replace)]
    public void MakingAndReplacing_AskAtMost(AccessActions action)
    {
        var yes = Says(_claude, action | AccessActions.Use, _everywhere, AccessRule.Allow);
        Assert.Equal([(AccessRule.Allow, AccessRule.Ask), (AccessRule.Ask, AccessRule.Ask), (AccessRule.Block, AccessRule.Block)], new[] { yes, yes with { Answer = AccessRule.Ask }, yes with { Answer = AccessRule.Block } }.Select(sentence =>
        {
            var access = _map.Follow(Over([sentence]));
            var request = Request(access, _claude, action, _inDev, _secret, _dev);
            return (access.Decide(request, _now).Answer, request.Decide(_now).Answer);
        }));
        Assert.Equal(AccessRule.Allow, Decide([yes], _inDev, _dev));
    }

    [Fact]
    public void MakingASecret_FollowsUsingThatStagesKeys_UnlessASentenceSaysOtherwise()
    {
        var devFree = Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var all = Says(_all, AccessActions.Make, _everywhere, AccessRule.Allow);

        Assert.Equal((AccessRule.Allow, devFree.Id), Make([devFree], "env:shopfront"));
        Assert.Equal(AccessRule.Ask, Make([devFree], "env:shopfront:prod").Answer);
        Assert.Equal(AccessRule.Block, Make([devFree with { Answer = AccessRule.Block }], "env:shopfront").Answer);
        Assert.Equal(AccessRule.Ask, Make([devFree, Says(_claude, AccessActions.Make, _shopfrontDev, AccessRule.Ask)], "env:shopfront").Answer);
        Assert.Equal(AccessRule.Allow, Make([all], "env:shopfront:prod").Answer);

        // Allowed in commands alone, using the stage's keys still asks one way.
        Assert.Equal(AccessRule.Ask, Make([devFree with { Actions = AccessActions.Commands }], "env:shopfront").Answer);

        // What all agents are asked about is asked, unless the agent's own sentence is about making.
        Assert.Equal((AccessRule.Ask, all.Id), Make([all with { Answer = AccessRule.Ask }, devFree], "env:shopfront"));
        Assert.Equal(AccessRule.Allow, Make([all with { Answer = AccessRule.Ask }, devFree with { Actions = AccessActions.Make }], "env:shopfront").Answer);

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
        var field = Says(_claude, AccessActions.Read, new AccessPlace { Vault = _vault, Item = _inDev, Field = _key }, AccessRule.Allow);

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
            var free = Says(_all, action, _everywhere, AccessRule.Allow, kind);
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
        Assert.Equal(AccessRule.Allow, Ask(later.Follow(Over(pattern)), _claude, AccessActions.Commands, _inBoth, _secret).Answer);

        // One that can't be read forbids nothing it says, but nothing goes unasked past it.
        var unread = _map.Follow(Over(Says(_all, AccessActions.Use, new AccessPlace { Pattern = "tag:nonsense" }, AccessRule.Block), Says(_claude, AccessActions.Use, _everywhere, AccessRule.Allow)));
        Assert.Equal(AccessRule.Ask, Ask(unread, _claude, AccessActions.Commands, _inDev, _secret).Answer);
        Assert.Equal(PlaceState.Unknown, Assert.Single(unread.Attention).State);
    }

    [Fact]
    public void WhatAnAgentSees_IsWhatWasShownAndNeverBlocksEveryAction()
    {
        var hidden = new SightSentence("hidden", _all, _shopfrontProd, Sight.Never);
        var everything = new SightSentence("everything", _claude, _everywhere, Sight.Shown);
        var defaults = _map.Follow(AccessSentences.Defaults);
        var shut = _map.Follow(With(Over(Says(_all, AccessActions.Use, new AccessPlace { Vault = _vault, Item = _inProd }, AccessRule.Allow)), hidden));

        Assert.Equal((Sight.Shown, "default-projects"), See(defaults, _claude, AccessActions.Read, _inProd, _private));
        Assert.Equal((Sight.Unlisted, null), See(defaults, _claude, AccessActions.Read, _login, _secret));
        Assert.Equal(Sight.Shown, See(_map.Follow(With(Over(), everything)), _claude, AccessActions.Read, _login, _secret).Sight);
        Assert.Equal(Sight.Unlisted, See(_map.Follow(With(Over(), everything)), _codex, AccessActions.Read, _login, _secret).Sight);

        // Hidden in production alone, a key also in dev is seen there and used there.
        Assert.Equal(Sight.Shown, See(shut, _claude, AccessActions.Read, _inBoth, _secret).Sight);
        Assert.Equal(AccessRule.Ask, Ask(shut, _claude, AccessActions.Commands, _inBoth, _secret, _dev).Answer);
        Assert.All(_actions, action => Assert.Equal(new AccessDecision(AccessRule.Block, "hidden"), Ask(shut, _claude, action, _inProd, _secret)));
    }

    [Fact]
    public void ValuesAtOnce_GoByTheAgentsOwnNumberThenAllAgentsThenFour_AndTheLowerOfTwo()
    {
        static AccessSentences Said(params (Who Who, int Most)[] said) => AccessSentences.Defaults with { Together = [.. said.Select((each, at) => new TogetherSentence($"t{at}", each.Who, each.Most))] };

        Assert.Equal(4, Said().MostTogether(_claude));
        Assert.Equal((6, 2, 2), (Said((_all, 2), (_claude, 6)).MostTogether(_claude), Said((_all, 2), (_claude, 6)).MostTogether(_codex), Said((_all, 2), (_claude, 6)).MostTogether(_all)));
        Assert.Equal(3, Said((_claude, 5), (_claude, 3)).MostTogether(_claude));

        // Rules that can't be used keep only what holds an agent to fewer.
        var kept = AccessSentences.OnlyRefusing([Said((_all, 2), (_claude, 6))]);
        Assert.Equal((2, 2), (kept.MostTogether(_claude), kept.MostTogether(_codex)));
        Assert.Equal(4, AccessSentences.OnlyRefusing([Said((_all, 6))]).MostTogether(_codex));
    }

    /// <summary>No value is read where nothing is said. An agent goes by its own setting, then by all agents'; one with a scope of its own that says nothing of it reads none.</summary>
    [Fact]
    public void ReadingValues_GoesByTheAgentsOwnSettingThenAllAgents()
    {
        ReadingSentence all = new("all", _all, IsOn: true), mine = new("mine", _claude, IsOn: false);
        LinkedAccess Said(IReadOnlyList<ReadingSentence> reading, params SightSentence[] seen) => _map.Follow(AccessSentences.Defaults with { Reading = reading, Seen = [.. AccessSentences.Defaults.Seen, .. seen] });

        Assert.Equal((false, null), Said([]).Reads(_claude));
        Assert.Equal((true, "all"), Said([all]).Reads(_claude));
        Assert.Equal((false, "mine"), Said([all, mine]).Reads(_claude));
        Assert.Equal((true, "all"), Said([all, mine]).Reads(_codex));
        Assert.False(Said([all], new SightSentence("own", _claude, AccessPlace.Everywhere, Sight.Shown)).Reads(_claude).IsOn);
        Assert.True(Said([]).Reads(Who.Terminals).IsOn);
    }

    [Fact]
    public void ADecision_SaysWhichSentenceDecided()
    {
        var free = Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var map = _map.Follow(Over(free));

        Assert.Equal(new AccessDecision(AccessRule.Allow, free.Id), Ask(map, _claude, AccessActions.Commands, _inDev, _secret, _dev));
        Assert.Equal(new AccessDecision(AccessRule.Ask, "default-ask"), Ask(map, _codex, AccessActions.Commands, _inDev, _secret, _dev));
        Assert.Equal(new AccessDecision(AccessRule.Block, null), Ask(_map.Follow(new AccessSentences([], [], [])), _claude, AccessActions.Commands, _inDev, _secret));
        Assert.Equal(AccessRule.Ask, AccessRequest.DecideAll([Request(map, _claude, AccessActions.Commands, _inDev, _secret, _dev), Request(map, _claude, AccessActions.Commands, _inDev, _private, _dev)], _now).Answer);
        Assert.Equal(AccessRule.Block, AccessRequest.DecideAll([], _now).Answer);
    }

    [Fact]
    public void ARequestAboutTwoActions_OrAPlaceWhosePartsDontFit_IsRefused()
    {
        AccessPlace[] unfit =
        [
            new() { Vault = _vault, Stage = "stage0" }, new() { Vault = _vault, Field = _key },
            new() { Vault = _vault, InSight = true, Item = _inDev }, _shopfront with { Folder = _work },

            // What goes by an ID is in one vault, and a pattern names no project.
            new() { Item = _inDev }, _shopfront with { Vault = null }, new() { Folder = _work }, new() { Names = new ProjectNames("shopfront", null) },
            new() { Vault = _vault, Pattern = "tag:env:shopfront" },
        ];

        Assert.Throws<ArgumentException>(() => Ask(_map.Follow(AccessSentences.Defaults), _claude, AccessActions.Use, _inDev, _secret));
        Assert.All(unfit, place => Assert.Throws<ArgumentException>(() => _map.Follow(Over(Says(_all, AccessActions.Use, place, AccessRule.Allow)))));
        Assert.Throws<ArgumentException>(() => _map.Follow(With(Over(), new SightSentence("seen", _all, _inSight, Sight.Shown))));
    }

    /// <summary>Everything an agent can see is everything, by whichever name an earlier keypaste kept it, and lies around every narrower place.</summary>
    [Fact]
    public void EverythingItCanSee_CoversWhatIsShownToThatAgent()
    {
        var free = Says(_claude, AccessActions.Use, _inSight, AccessRule.Allow);
        var never = free with { Id = "never", Answer = AccessRule.Block };
        var shown = With(Over(free), new SightSentence("shown", _all, _bank, Sight.Shown));

        Assert.Equal(AccessRule.Allow, Decide([free], _inDev, _dev));
        Assert.Equal(AccessRule.Ask, Decide([free], _login));
        Assert.Equal(AccessRule.Allow, Ask(_map.Follow(shown), _claude, AccessActions.Commands, _login, _secret).Answer);
        Assert.Equal(AccessRule.Ask, Ask(_map.Follow(shown), _codex, AccessActions.Commands, _login, _secret).Answer);

        Assert.Equal(AccessRule.Block, Decide([free, Says(_claude, AccessActions.Use, _everywhere, AccessRule.Block)], _inDev, _dev));
        Assert.Equal(AccessRule.Block, Decide([never, Says(_claude, AccessActions.Use, _everywhere, AccessRule.Allow)], _inDev, _dev));
        Assert.All(
            new[] { _shopfront, _production, new() { Vault = _vault, Item = _inProd }, new() { Pattern = "env/**" }, new() { Stages = StageKind.Any } },
            place => Assert.Equal(AccessRule.Allow, Decide([never, Says(_claude, AccessActions.Use, place, AccessRule.Allow)], _inProd, _prod)));

        // A never for all agents about one place isn't undone by a yes that doesn't name it.
        Assert.Equal(AccessRule.Block, Decide([free, Says(_all, AccessActions.Use, _shopfront, AccessRule.Block)], _inDev, _dev));
    }

    [Theory]
    [InlineData(AccessRule.Block)]
    [InlineData(AccessRule.Ask)]
    public void AYesWithAnEnd_SetsTheSentenceItReplacesAside_AndItHoldsAgainAfter(AccessRule older)
    {
        var lasting = Says(_claude, AccessActions.Use, _shopfront, older);
        var hour = Says(_claude, AccessActions.Use, _shopfront, AccessRule.Allow) with { End = AccessEnd.At(_now.AddHours(1)) };
        var session = hour with { Id = "session", End = AccessEnd.AtLock };
        AccessDecision At(AccessSentences sentences, DateTimeOffset time) => Request(_map.Follow(sentences), _claude, AccessActions.Commands, _inDev, _secret, _dev).Decide(time);

        var timed = With(Over(lasting), hour);
        Assert.Equal(new AccessDecision(AccessRule.Allow, hour.Id), At(timed, _now));
        Assert.Equal(new AccessDecision(older, lasting.Id), At(timed, _now.AddHours(1)));
        Assert.Equal(timed.Access, timed.SinceUnlock(new HashSet<string>(StringComparer.Ordinal)).Access);

        var until = With(timed, session);
        Assert.DoesNotContain(until.Access, sentence => sentence.Id == hour.Id);
        Assert.Equal(new AccessDecision(AccessRule.Allow, "session"), At(until, _now.AddYears(1)));
        Assert.Equal(until.Access, until.SinceUnlock(until.UntilLock).Access);
        Assert.Equal(new AccessDecision(older, lasting.Id), At(until.SinceUnlock(new HashSet<string>(StringComparer.Ordinal)), _now));

        // Written with no end, a sentence takes the place of both.
        Assert.Equal([.. AccessSentences.Defaults.Access.Select(sentence => sentence.Id), "new"], With(until, lasting with { Id = "new" }).Access.Select(sentence => sentence.Id));
    }

    [Fact]
    public void WhatIsSeenUntilATime_IsAsBeforeAfterIt()
    {
        var never = new SightSentence("never", _claude, _shopfront, Sight.Never);
        var hour = never with { Id = "hour", Sight = Sight.Shown, End = AccessEnd.At(_now.AddHours(1)) };
        var request = Request(_map.Follow(With(With(Over().Reading(_claude), never), hour)), _claude, AccessActions.Read, _inDev, _secret);

        Assert.Equal((Sight.Shown, "hour"), request.Sees(_now));
        Assert.Equal((Sight.Never, "never"), request.Sees(_now.AddHours(1)));
        Assert.Equal((AccessRule.Ask, AccessRule.Block), (request.Decide(_now).Answer, request.Decide(_now.AddHours(1)).Answer));
    }

    [Fact]
    public void Terminals_AreNotAmongAllAgents_AndAnUnnamedAgentIs()
    {
        var free = _map.Follow(Over(Says(_all, AccessActions.Use, _everywhere, AccessRule.Allow)));
        var terminals = _map.Follow(Over(Says(Who.Terminals, AccessActions.Use, _everywhere, AccessRule.Allow)));
        AccessRule Now(LinkedAccess access, Who who, RuledType kind, AccessActions action = AccessActions.Commands) => Ask(access, who, action, _inDev, kind, _dev).Answer;

        Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Now(free, _claude, _secret), Now(free, Who.Terminals, _secret)));
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Now(terminals, _claude, _secret), Now(terminals, Who.Terminals, _secret)));
        Assert.Equal(AccessRule.Block, Now(terminals, Who.Terminals, _private, AccessActions.Read));
        Assert.Equal(Sight.Shown, See(terminals, Who.Terminals, AccessActions.Read, _inDev, _secret).Sight);

        // One without a name of its own is held to what all agents are, for every action.
        Assert.All(new[] { null, string.Empty, "*" }, label => Assert.Equal((AccessRule.Allow, AccessRule.Ask), (Now(free, Who.Asking(label), _secret), Now(free, Who.Asking(label), _secret, AccessActions.Read))));
        Assert.Equal(_claude, Who.Asking("claude-code"));
        Assert.Throws<ArgumentException>(() => Who.Agent("*"));
    }

    [Fact]
    public void AStageThePersonCountsAsProduction_IsUnderTheProductionSentences()
    {
        var map = Map(Item(_inDev, "env/shopfront", "env:shopfront:live"));
        var never = Over(Says(_all, AccessActions.Use, _production, AccessRule.Block), Says(_all, AccessActions.Use, new AccessPlace { Stages = StageKind.Development }, AccessRule.Allow));

        Assert.Equal(AccessRule.Allow, Ask(map.Follow(never), _claude, AccessActions.Commands, _inDev, _secret).Answer);
        Assert.Equal(AccessRule.Block, Ask(map.Follow(never with { Stages = [new KnownStage("stage4", IsProduction: true)] }), _claude, AccessActions.Commands, _inDev, _secret).Answer);
    }

    /// <summary>A yes for a project's stage doesn't open what a never on every project's keys refuses, and one naming the key does.</summary>
    [Fact]
    public void ANeverForAGroupOfFields_GivesWayOnlyToTheFieldItself()
    {
        var never = Says(_all, AccessActions.Use, new AccessPlace { Vault = _vault, Fields = FieldGroup.ProjectKeys }, AccessRule.Block);
        var stage = Says(_claude, AccessActions.Use, _shopfrontDev, AccessRule.Allow);
        var key = Says(_claude, AccessActions.Use, new AccessPlace { Vault = _vault, Item = _inDev, Field = _key }, AccessRule.Allow);

        Assert.Equal(AccessRule.Block, Ask(_map.Follow(Over(never, stage)), _claude, AccessActions.Commands, _inDev, _secret).Answer);
        Assert.Equal(AccessRule.Allow, Ask(_map.Follow(Over(never, key)), _claude, AccessActions.Commands, _inDev, _secret).Answer);
        Assert.Equal(AccessRule.Ask, Ask(_map.Follow(Over(never)), _claude, AccessActions.Commands, _login, _secret).Answer);
    }

    /// <summary>One about a kind of value in a field is more exact than one about the field.</summary>
    [Fact]
    public void AYesForAFieldsPrivateKey_BeatsANeverForTheField()
    {
        var never = Says(_claude, AccessActions.Read, new AccessPlace { Vault = _vault, Item = _inDev, Field = _key }, AccessRule.Block);

        Assert.Equal(AccessRule.Allow, Decide([never, never with { Id = "named", Kind = _private, Answer = AccessRule.Allow }], _inDev, _dev, _private, AccessActions.Read));
        Assert.Equal(AccessRule.Block, Decide([never, never with { Id = "named", Kind = _private, Answer = AccessRule.Allow }], _inDev, _dev, _secret, AccessActions.Read));
    }

    [Fact]
    public void ADefault_IsReplacedByADefault_AndNeverByThePersonsSentence()
    {
        var ask = AccessSentences.Defaults.Access.Single(sentence => sentence.Id == "default-ask");
        var free = ask with { Id = "looser", Answer = AccessRule.Allow };

        Assert.Equal(AccessRule.Allow, Ask(_map.Follow(With(Over(), free)), _claude, AccessActions.Commands, _inDev, _secret).Answer);
        Assert.Contains(ask, With(Over(), free with { IsDefault = false }).Access);
    }

    [Fact]
    public void ANewSentence_ReplacesTheOldOneForTheSameThing()
    {
        var never = Says(_claude, AccessActions.Use, _shopfront, AccessRule.Block);
        var kept = With(Over(never), Says(_claude, AccessActions.Commands, _shopfront, AccessRule.Allow));
        var access = _map.Follow(kept);

        Assert.Equal(AccessRule.Allow, Ask(access, _claude, AccessActions.Commands, _inDev, _secret).Answer);
        Assert.Equal(AccessRule.Block, Ask(access, _claude, AccessActions.WebRequests, _inDev, _secret).Answer);
        Assert.Equal(never.Id, Ask(access, _claude, AccessActions.WebRequests, _inDev, _secret).By);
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
            new() { Vault = _vault }, new() { Vault = _vault, Item = _inBoth }, new() { Vault = _vault, Item = _inBoth, Field = _key }, new() { Vault = _vault, Project = "blogblog" }, new() { Pattern = "env/**" },
            new() { Vault = _vault, Folder = _work }, new() { Fields = FieldGroup.ProjectKeys }, new() { Vault = _vault, Fields = FieldGroup.CustomFields }, _inSight, new() { Vault = _vault, InSight = true },
        ];
        List<(Who Who, AccessActions Action, string Item, RuledType Kind, KeyStage? Asked)> requests =
        [
            .. from who in new[] { _claude, _codex, Who.Asking(null), Who.Terminals }
               from kind in new[] { _secret, _private }
               from action in _actions
               from item in new[] { _inDev, _inProd, _inBoth, _inTwoProjects, _login }
               from asked in new[] { null, _dev, _prod, _blog }
               select (who, action, item, kind, asked),
        ];
        var answers = new HashSet<(AccessActions, AccessRule)>();

        for (var round = 0; round < 150; round++)
        {
            List<AccessSentence> written =
            [
                .. Enumerable.Range(0, random.Next(2, 5)).Select(_ => Says(
                    random.Next(4) switch { 0 or 1 => _all, 2 => _claude, _ => random.Next(2) == 0 ? _codex : Who.Terminals },
                    (AccessActions)random.Next(1, 256),
                    places[random.Next(places.Length)],
                    (AccessRule)random.Next(3),
                    kinds[random.Next(kinds.Length)]) with { End = random.Next(8) switch { 0 => AccessEnd.AtLock, 1 => AccessEnd.At(_now), 2 => AccessEnd.At(_now.AddHours(1)), _ => null } }),
            ];
            var added = written[^1];
            var access = _map.Follow(Over([.. written]));
            var reversed = _map.Follow(Over() with { Access = [.. Over([.. written]).Access.Reverse()] });
            var without = _map.Follow(Over([.. written.SkipLast(1)]));

            foreach (var (who, action, item, kind, asked) in requests)
            {
                var request = Request(access, who, action, item, kind, asked);
                var decided = access.Decide(request, _now);
                Assert.Equal(decided, Ask(reversed, who, action, item, kind, asked));
                answers.Add((action, decided.Answer));

                if (decided.Answer == AccessRule.Allow)
                {
                    var by = written.Single(sentence => sentence.Id == decided.By);
                    Assert.True(by.Answer == AccessRule.Allow && by.End?.Time != _now && (by.Kind == kind || (by.Kind is null && !kind.NamedOnly)), $"{by} let out {kind.Token} of {item}");
                    Assert.True(by.Who == who || (by.Who == _all && who != Who.Terminals), $"{by} let in {who}");
                    Assert.True((by.Actions & action) != 0 || (action == AccessActions.Make && (by.Actions & AccessActions.Use) != 0), $"{by} allowed {action}");
                    Assert.True(request.JudgedIn.Any(judged => LiesIn(by.Place, judged.Item, judged.In)), $"{by} let out {item} asked for in {asked}");
                }

                var before = Ask(without, who, action, item, kind, asked).Answer;
                Assert.False(
                    DecidedRule.Strictness(added.Answer) >= DecidedRule.Strictness(before) && DecidedRule.Strictness(decided.Answer) < DecidedRule.Strictness(before),
                    $"adding {added} loosened {before} to {decided} for {who} to {action} {kind.Token} of {item} in {asked}");
            }
        }

        Assert.Equal(_actions.Length * 3, answers.Count);
    }

    /// <summary>Whether a place holds the generated test's field of an item in a stage, told without the code under test. Under the defaults, what a project uses is in sight.</summary>
    private static bool LiesIn(AccessPlace place, MappedItem item, ItemPlace? stage) =>
        (place.Item is null || place.Item == item.Id)
        && (place.Folder is null || item.Folders.Contains(place.Folder))
        && (place.Pattern is null || item.Name!.GroupPath.StartsWith("env/", StringComparison.Ordinal))
        && (place.Project is null || place.Project == stage?.Project)
        && (place.Stage is null || place.Stage == stage?.Stage)
        && (!place.InSight || stage is not null)
        && (place.Stages is not { } kind || (stage is not null && (kind == StageKind.Any || (kind == StageKind.Production) == (stage.Named.Stage == "prod"))));

    private static AccessSentence Says(Who who, AccessActions actions, AccessPlace place, AccessRule answer, RuledType? kind = null) =>
        new(AccessStatement.NewId(), who, actions, place, kind, answer);

    private static AccessSentences With(AccessSentences sentences, AccessSentence added) => _map.Follow(sentences).With(added);

    private static AccessSentences With(AccessSentences sentences, SightSentence added) => _map.Follow(sentences).With(added);

    private static AccessSentences Over(params AccessSentence[] written) => AccessMaps.Over([AccessMaps.Known(_vault)], written);

    private static MappedItem Item(string id, string group, params string[] tags) => new(id, new EntryName(group, id), tags, []);

    private static AccessMap Map(params MappedItem[] items) => AccessMaps.Of(_vault, _records, items, _work, _aws);

    private static AccessRequest Request(LinkedAccess access, Who who, AccessActions action, string item, RuledType kind, KeyStage? asked = null) =>
        access.Request(who, action, item, RequestSubject.OfField(_key), kind, asked)!;

    private static AccessDecision Ask(LinkedAccess access, Who who, AccessActions action, string item, RuledType kind, KeyStage? asked = null) =>
        access.Decide(Request(access, who, action, item, kind, asked), _now);

    private static (Sight Sight, string? By) See(LinkedAccess access, Who who, AccessActions action, string item, RuledType kind) =>
        Request(access, who, action, item, kind).Sees(_now);

    private static AccessRule Decide(AccessSentence[] written, string item, KeyStage? asked = null, RuledType? kind = null, AccessActions action = AccessActions.Commands) =>
        Ask(_map.Follow(Over(written)), _claude, action, item, kind ?? _secret, asked).Answer;

    private static (AccessRule Answer, string? By) Make(AccessSentence[] written, string tag)
    {
        // What the sentences come to, before a request is answered.
        var access = _map.Follow(Over(written));
        var (answer, by) = access.Decide(access.RequestForNewItem(_claude, AccessActions.Make, RequestSubject.OfField(_key), _secret, [tag], []), _now);
        return (answer, by);
    }
}
