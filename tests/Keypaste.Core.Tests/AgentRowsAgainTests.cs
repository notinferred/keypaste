using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a person chose on a page or a card, held against what the engine answers once other choices follow.</summary>
[Trait("Level", "Integration")]
public sealed class AgentRowsAgainTests : IDisposable
{
    private const AccessActions Ruled = AccessActions.Read | AccessActions.Use;
    private static readonly Who _claude = Who.Agent("Claude Code");
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 14, 20, 0, TimeSpan.Zero);
    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType _privateKey = new(FieldType.PrivateKey);
    private readonly AccessVault _vault = new();
    private readonly AskedKey _dev;
    private readonly AskedKey _production;
    private readonly AskedKey _blog;
    private readonly AskedKey _login;

    public AgentRowsAgainTests()
    {
        _dev = _vault.Key("shopfront", "dev", "DATABASE_URL");
        _production = _vault.Key("shopfront", "production", "DATABASE_URL");
        _blog = _vault.Key("blog", "dev", "TOKEN");
        _login = _vault.Login("Work", "Northwind");
    }

    public void Dispose() => _vault.Dispose();

    private AgentAccessPage Page(bool isAlone = true) => new(_vault, _claude, isAlone, _now, _ => "Northwind");

    private AskedKey KeyAt(string at) => at switch { "dev" => _dev, "production" => _production, "blog" => _blog, _ => _login };

    private AskedPlace? PlaceAt(string at) => at switch { "dev" or "production" => _vault.Place("shopfront", at), "blog" => _vault.Place("blog", "dev"), _ => null };

    private AgentAsk Ask(AskedFor what, string at = "dev") => new(_claude, "Claude Code", what, [KeyAt(at)]) { In = PlaceAt(at), What = "npm run x" };

    private AccessRule Get(AccessActions action, string at = "dev", RuledType? kind = null) =>
        _vault.Current.Request(_claude, action, KeyAt(at).Item!, KeyAt(at).Field, kind ?? _secret)!.Decide(_now).Answer;

    private AccessPlace Vault => new() { Vault = _vault.Current.Vault };

    private AccessPlace In(string at, bool isWhole = false)
    {
        var place = PlaceAt(at)!;
        return Vault with { Project = place.ProjectId, Stage = isWhole ? null : place.EnvironmentId, Names = new ProjectNames(place.Project, isWhole ? null : place.Environment) };
    }

    private void Say(Who who, AccessActions actions, AccessPlace place, RuledType? kind, AccessRule answer) =>
        _vault.Keep(_vault.Current.With(new AccessSentence(AccessStatement.NewId(), who, actions, place, kind, answer)));

    private void Give(AskedFor what, string at, YesSize? size = null)
    {
        var yes = AgentYes.First(Ask(what, at), _vault, _now)!;
        _vault.Keep(YesTerms.Of(size is { } one ? yes with { Size = one } : yes, _vault, _now));
    }

    private void Change(Func<LinkedAccess, AccessSentences> change) => _vault.Keep(change(_vault.Current));

    private string Lines(bool isAlone = true) => string.Join("; ", Page(isAlone).CanUse().Select(row => $"{Word.Join(row.Name)}: {row.AnswerWords} {row.Except}"));

    [Theory]
    [InlineData(true, WhenItAsks.EveryTime)]
    [InlineData(true, WhenItAsks.PerProject)]
    [InlineData(false, WhenItAsks.EveryTime)]
    [InlineData(false, WhenItAsks.PerProject)]
    public void ChoosingWhenItAsks_KeepsAProjectsYes(bool isAlone, WhenItAsks when)
    {
        Give(AskedFor.Command, "dev");
        Assert.Equal(AccessRule.Allow, Get(AccessActions.Commands));
        Change(Page(isAlone).Ask(when));
        Assert.True(Get(AccessActions.Commands) == AccessRule.Allow, Lines(isAlone));
    }

    [Theory]
    [InlineData(WhenItAsks.EveryTime)]
    [InlineData(WhenItAsks.PerProject)]
    public void ChoosingWhenItAsks_KeepsTheAnswerForMaking(WhenItAsks when)
    {
        Change(Page().Answer(Page().Doing(AccessActions.Make)[0], AccessRule.Block, null));
        Assert.Equal(AccessRule.Block, Get(AccessActions.Make));
        Change(Page().Ask(when));
        Assert.Equal(AccessRule.Block, Get(AccessActions.Make));
    }

    [Theory]
    [InlineData(true, AccessRule.Block)]
    [InlineData(true, AccessRule.Ask)]
    [InlineData(false, AccessRule.Block)]
    [InlineData(false, AccessRule.Ask)]
    public void AnAnswerAddedForAnEnvironment_TakesEffect(bool isAlone, AccessRule answer)
    {
        Give(AskedFor.Command, "dev");
        Change(Page(isAlone).Add(In("dev"), answer, null));
        Assert.True(Get(AccessActions.Commands) == answer, Get(AccessActions.Commands) + " | " + Lines(isAlone));
    }

    [Theory]
    [InlineData(true, "dev")]
    [InlineData(true, "login")]
    [InlineData(false, "dev")]
    [InlineData(false, "login")]
    public void ANeverAddedForAnItem_TakesEffect(bool isAlone, string at)
    {
        Give(AskedFor.Command, at, YesSize.Key);
        Change(Page(isAlone).Add(Vault with { Item = KeyAt(at).Item }, AccessRule.Block, null));
        Assert.True(Get(AccessActions.Commands, at) == AccessRule.Block, Get(AccessActions.Commands, at) + " | " + Lines(isAlone));
    }

    [Fact]
    public void ARowForOneField_NamesIt()
    {
        Say(_claude, Ruled, Vault with { Item = _login.Item, Field = RequestSubject.OfField("username") }, null, AccessRule.Block);
        Assert.Equal(AccessRule.Ask, Get(AccessActions.Commands, "login"));
        Assert.Contains("username", Word.Join(Page().CanUse()[0].Name), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheRowForReading_SaysWhatIsRefused()
    {
        var row = Page().Doing(AccessActions.Read)[0];
        var got = Get(AccessActions.Read, "dev", _privateKey);
        Assert.True(got == row.Answer || row.Except.Length > 0 || Page().Doing(AccessActions.Read).Count > 1, $"{row.AnswerWords} {row.Except}, private key {got}");
    }

    [Fact]
    public void AskingForReading_LeavesPrivateKeysAsTheyWere()
    {
        Say(_claude, AccessActions.Read, In("dev"), null, AccessRule.Allow);
        var before = Get(AccessActions.Read, "dev", _privateKey);
        Change(Page().Answer(Page().Doing(AccessActions.Read).Single(row => row.Place.Stage is not null), AccessRule.Ask, null));
        Assert.Equal(before, Get(AccessActions.Read, "dev", _privateKey));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARuleForCommands_IsSaidAsThat(bool isAlone)
    {
        Say(_claude, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Block);
        Assert.True(Get(AccessActions.WebRequests) == AccessRule.Block || Lines(isAlone).Contains("ommand", StringComparison.Ordinal), $"web requests {Get(AccessActions.WebRequests)} | {Lines(isAlone)}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnEnvironmentsYes_TakesEffectBesideARuleForCommands(bool isAlone)
    {
        Say(_claude, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Block);
        var sizes = AgentYes.Sizes(Ask(AskedFor.Command), _vault, _now).Count;
        Change(Page(isAlone).Add(In("dev"), AccessRule.Allow, null));
        Assert.True(Get(AccessActions.Commands) == AccessRule.Allow, $"card sizes {sizes} | {Lines(isAlone)}");
    }

    [Fact]
    public void ASwitchToANewValue_NamesEachKey()
    {
        AgentAsk ask;

        try
        {
            ask = new(_claude, "Claude Code", AskedFor.Replace, [_dev, _blog]) { In = PlaceAt("dev") };
        }
        catch (ArgumentException)
        {
            return;
        }

        var words = AskWords.Of(ask);
        Assert.True(words.IsCut || (words.Question + string.Join(' ', words.Lines.Select(Word.Join))).Contains("TOKEN", StringComparison.Ordinal), words.Question);
    }

    /// <summary>One sentence about several actions means what one for each would.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SeveralActionsInOneSentence_MeanWhatOneForEachMeans(bool looser)
    {
        _vault.Keep(Page().See(SeenChoice.Everything)(_vault.Current));
        AccessPlace[] places = [In("dev"), In("dev", true), Vault with { Stages = StageKind.Development }, Vault with { InSight = true }, Vault, Vault with { Item = _dev.Item }, AccessPlace.Everywhere];
        AccessActions[] sets = [AccessActions.Use, AccessActions.Use | AccessActions.Make, Ruled, AccessActions.Commands, AccessActions.Read];
        AccessRule[] rules = [AccessRule.Allow, AccessRule.Ask, AccessRule.Block];
        Random random = new(4);
        Dictionary<string, int> wrong = [];

        for (var round = 0; round < 6000; round++)
        {
            List<AccessSentence> said = [.. Enumerable.Range(0, 2 + (round % 2)).Select(_ => new AccessSentence(AccessStatement.NewId(), random.Next(3) == 0 ? Who.AllAgents : _claude, sets[random.Next(sets.Length)], places[random.Next(places.Length)], random.Next(4) == 0 ? _secret : null, rules[random.Next(3)]))];
            var defaults = _vault.Current.Sentences;
            var whole = _vault.Read(defaults with { Access = [.. defaults.Access, .. said] });
            var split = _vault.Read(defaults with { Access = [.. defaults.Access, .. said.SelectMany(one => new[] { AccessActions.Commands, AccessActions.WebRequests, AccessActions.Make, AccessActions.Read }.Where(action => (one.Actions & action) == action).Select(action => one with { Id = AccessStatement.NewId(), Actions = action }))] });

            foreach (var action in new[] { AccessActions.Commands, AccessActions.WebRequests, AccessActions.Make, AccessActions.Read })
            {
                var one = whole.Decide(whole.Request(_claude, action, _dev.Item!, _dev.Field, _secret)!, _now).Answer;
                var each = split.Decide(split.Request(_claude, action, _dev.Item!, _dev.Field, _secret)!, _now).Answer;

                if (one != each && (Rank(one) < Rank(each)) == looser)
                {
                    var key = $"{action} {each} became {one}: " + (said.Count > 2 ? "three" : string.Join(" + ", said.Select(s => $"{s.Who.Name ?? "all"} {s.Actions} {Array.IndexOf(places, s.Place)} {s.Kind?.Token} {s.Answer}")));
                    wrong[key] = wrong.GetValueOrDefault(key) + 1;
                }
            }
        }

        Assert.True(wrong.Count == 0, $"{wrong.Values.Sum()}:\n{string.Join('\n', wrong.Take(14).Select(one => one.Key))}");

        static int Rank(AccessRule answer) => answer switch { AccessRule.Allow => 0, AccessRule.Ask => 1, _ => 2 };
    }

    private sealed record Probe(string At, AccessActions Action);

    private Dictionary<Probe, AccessRule> All() => (
        from at in new[] { "dev", "production", "blog", "login" }
        from action in new[] { AccessActions.Commands, AccessActions.WebRequests, AccessActions.Read }.Concat(AgentAccessPage.Changes)
        select new Probe(at, action)).ToDictionary(probe => probe, probe => Get(probe.Action, probe.At));

    private bool Names(AccessRow row, Probe probe)
    {
        var (place, at) = (row.Place, PlaceAt(probe.At));
        return ((row.Actions & probe.Action) != 0 || (probe.Action == AccessActions.Make && row.Actions == AccessActions.Use))
            && (row.Kinds.Count == 0 || row.Kinds.Contains(_secret))
            && (place.Item is null || string.Equals(place.Item, KeyAt(probe.At).Item, StringComparison.OrdinalIgnoreCase))
            && (place.Project is null || place.Project == at?.ProjectId)
            && (place.Stage is null || place.Stage == at?.EnvironmentId)
            && (place.Stages is not { } stages || (stages == StageKind.None ? at is null : at is not null && (stages == StageKind.Any || (stages == StageKind.Production) == (probe.At == "production"))))
            && (!place.InSight || row.Actions != AccessActions.Use || row.Kinds.Count > 0 || at is null);
    }

    private static int Strictness(AccessRule answer) => answer switch { AccessRule.Allow => 0, AccessRule.Ask => 1, _ => 2 };

    private static int Exactness(AccessPlace place) => place switch { { Item: not null } => 3, { Stage: not null } => 2, { Project: not null } or { Stages: not null } => 1, _ => 0 };

    private List<AccessRow> Rows(bool isAlone) => [.. Page(isAlone).CanUse(), .. AgentAccessPage.Changes.Prepend(AccessActions.Read).SelectMany(action => Page(isAlone).Doing(action))];

    /// <summary>After a few choices as a person makes them, each answer of each row does what it names and leaves the rest.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AfterAFewChoices_EachAnswerDoesWhatItNames(bool isAlone)
    {
        _vault.Keep(Page().See(SeenChoice.Everything)(_vault.Current));
        var empty = _vault.Current.Sentences;
        List<string> moved = [], idle = [], untrue = [];

        for (var seed = 0; seed < 40; seed++)
        {
            Random random = new(seed);
            _vault.Keep(empty);
            List<string> done = [];

            for (var step = 0; step < 3; step++)
            {
                done.Add(Step(random, isAlone));
            }

            var start = _vault.Current.Sentences;
            var before = All();

            foreach (var row in Rows(isAlone).DistinctBy(row => row.Key))
            {
                if (row.Place.Project is not null && row.Place.Stage is null && row.Kinds.Count == 0 && row.Actions == AccessActions.Use)
                {
                    foreach (var at in new[] { "dev", "production" }.Where(at => row.Place.Project == PlaceAt(at)!.ProjectId))
                    {
                        var got = _vault.Current.RequestForNewItem(_claude, AccessActions.Commands, "password", _secret, [ProjectTagOf(at)], []).Decide(_now).Answer;

                        if (got != row.Answer && !row.Except.Contains(at, StringComparison.Ordinal) && !(row.Except.Length > 0 && row.Except["except ".Length..].Split([", ", " and "], StringSplitOptions.None).Contains("secrets", StringComparer.Ordinal)) && !row.Except.Contains("with", StringComparison.Ordinal))
                        {
                            untrue.Add($"{string.Join(", ", done)}: {Said(row)} but {at} {got}");
                        }
                    }
                }

                foreach (var answer in new[] { AccessRule.Allow, AccessRule.Ask, AccessRule.Block })
                {
                    _vault.Keep(start);
                    Change(Page(isAlone).Answer(row, answer, null));
                    var after = All();
                    moved.AddRange(after.Where(one => one.Value != before[one.Key] && !Names(row, one.Key)).Select(one => $"{string.Join(", ", done)}: {Said(row)} to {answer} moved {one.Key.At} {one.Key.Action} {before[one.Key]} to {one.Value}"));
                    moved.AddRange(after.Where(one => one.Value != before[one.Key] && Names(row, one.Key) && Rows(isAlone).Exists(other => Exactness(other.Place) > Exactness(row.Place) && other.Place != row.Place && (row.Kinds.Count == 0 || other.Kinds.Count > 0 || (other.IsOwn && Strictness(one.Value) < Strictness(other.Answer))) && (other.Actions & one.Key.Action) != 0 && Names(other, one.Key))).Select(one => $"{string.Join(", ", done)}: {Said(row)} to {answer} moved, past {string.Join(" and ", Rows(isAlone).Where(other => other.Key != row.Key && Exactness(other.Place) > Exactness(row.Place) && Names(other, one.Key)).Select(other => (other.IsOwn ? "own " : "general ") + Said(other)))}, {one.Key.At} {one.Key.Action} {before[one.Key]} to {one.Value}"));
                    var same = Rows(isAlone).FirstOrDefault(other => other.Place == row.Place && other.Actions == row.Actions && other.Kinds.SequenceEqual(row.Kinds) && !other.FollowsUse);

                    if (same is null ? answer != AccessRule.Ask && row.Actions != AccessActions.Make : same.Answer != answer)
                    {
                        idle.Add($"{string.Join(", ", done)}: {Said(row)} to {answer} gives {(same is null ? "no row" : Said(same))}");
                    }
                }

                _vault.Keep(start);
            }
        }

        Assert.True(moved.Count + idle.Count + untrue.Count == 0, $"moved {moved.Count}, idle {idle.Count}, untrue {untrue.Count}\n{string.Join('\n', Some(moved).Concat(Some(idle)).Concat(Some(untrue)))}");

        static IEnumerable<string> Some(List<string> all) => all.Distinct(StringComparer.Ordinal).Take(60);

        static string Said(AccessRow row) => $"[{row.For.Name ?? "all"} {row.Actions} {Word.Join(row.Name)}: {row.AnswerWords} {row.Except}]";
    }

    private static string ProjectTagOf(string at) => ProjectTag.TryFor("shopfront", at, out var tag, out _) ? tag : throw new InvalidOperationException();

    private string Step(Random random, bool isAlone)
    {
        var at = new[] { "dev", "production", "blog", "login" }[random.Next(4)];
        var answer = new[] { AccessRule.Allow, AccessRule.Ask, AccessRule.Block }[random.Next(3)];

        switch (random.Next(5))
        {
            case 0:
                Say(random.Next(2) == 0 ? _claude : Who.AllAgents, Ruled, random.Next(2) == 0 ? Vault : at == "login" ? Vault with { Item = _login.Item } : In(at, true), random.Next(2) == 0 ? _secret : null, answer == AccessRule.Allow ? AccessRule.Ask : answer);
                return "carried over " + answer;
            case 1:
                Change(Page(isAlone).Add(at == "login" ? Vault with { Item = _login.Item } : In(at), answer, null));
                return $"added {at} {answer}";
            case 2:
                Change(Page(isAlone).Answer(Page(isAlone).CanUse()[^(2 + random.Next(3))], answer, null));
                return "general " + answer;
            default:
                var what = new[] { AskedFor.Command, AskedFor.Command, AskedFor.Read, AskedFor.WebCall }[random.Next(4)];
                var ask = Ask(what, at);
                var sizes = AgentYes.Sizes(ask, _vault, _now);

                if (sizes.Count == 0)
                {
                    return "no yes";
                }

                var size = sizes[random.Next(sizes.Count)];
                _vault.Keep(YesTerms.Of(AgentYes.First(ask, _vault, _now)! with { Size = size, Until = null }, _vault, _now));
                return $"yes {what} {at} {size}";
        }
    }
}
