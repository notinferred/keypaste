using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a person chose on a page or a card, held against what the engine answers once other choices follow.</summary>
[Trait("Level", "Integration")]
public sealed class AgentPageChoicesTests : IDisposable
{
    private static readonly Who _claude = Who.Agent("Claude Code");
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 14, 20, 0, TimeSpan.Zero);
    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType _privateKey = new(FieldType.PrivateKey);
    private readonly AccessVault _vault = new();
    private readonly AskedKey _dev;
    private readonly AskedKey _production;
    private readonly AskedKey _blog;
    private readonly AskedKey _login;

    public AgentPageChoicesTests()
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

    private void FreePrivateKeys(bool isAlone)
    {
        _vault.Keep(Page(isAlone).See(SeenChoice.Everything)(_vault.Current));
        Change(Page(isAlone).Answer(Page(isAlone).CanUse()[^1], AccessRule.Allow, null));
        Assert.Equal(AccessRule.Allow, Get(AccessActions.Commands, "dev", _privateKey));
    }

    [Theory]
    [InlineData(true, "dev", false)]
    [InlineData(true, "login", false)]
    [InlineData(false, "dev", false)]
    [InlineData(false, "login", false)]
    [InlineData(true, "dev", true)]
    [InlineData(false, "login", true)]
    public void APlaceThatAsked_CanGoUnaskedAgain(bool isAlone, string at, bool isLock)
    {
        FreePrivateKeys(isAlone);
        var place = at == "login" ? Vault with { Item = _login.Item } : In(at);
        Change(Page(isAlone).Add(place, AccessRule.Ask, null));
        Assert.Equal(AccessRule.Ask, Get(AccessActions.Commands, at));
        var row = Page(isAlone).CanUse()[0];
        Change(Page(isAlone).Answer(row, AccessRule.Allow, isLock ? AccessEnd.AtLock : null));
        Assert.True(Get(AccessActions.Commands, at) == AccessRule.Allow, Lines(isAlone));
    }

    [Theory]
    [InlineData(true, WhenItAsks.EveryTime, WhenItAsks.Never)]
    [InlineData(true, WhenItAsks.EveryTime, WhenItAsks.PerProject)]
    [InlineData(true, WhenItAsks.PerProject, WhenItAsks.Never)]
    [InlineData(true, WhenItAsks.Never, WhenItAsks.EveryTime)]
    [InlineData(false, WhenItAsks.EveryTime, WhenItAsks.Never)]
    [InlineData(false, WhenItAsks.EveryTime, WhenItAsks.PerProject)]
    [InlineData(false, WhenItAsks.PerProject, WhenItAsks.Never)]
    [InlineData(false, WhenItAsks.Never, WhenItAsks.EveryTime)]
    public void WhenItAsks_CanBeChosenAgain(bool isAlone, WhenItAsks first, WhenItAsks next)
    {
        FreePrivateKeys(isAlone);
        Change(Page(isAlone).Ask(first));
        Assert.True(Page(isAlone).When() == first, $"first {Page(isAlone).When()}: {Lines(isAlone)}");
        Change(Page(isAlone).Ask(next));
        Assert.True(Page(isAlone).When() == next, $"then {Page(isAlone).When()}: {Lines(isAlone)}");
    }

    /// <summary>When it asks is about how often, so private keys and passkeys keep the answer they have, given or held back.</summary>
    [Theory]
    [InlineData(true, WhenItAsks.EveryTime)]
    [InlineData(true, WhenItAsks.PerProject)]
    [InlineData(true, WhenItAsks.Never)]
    [InlineData(false, WhenItAsks.EveryTime)]
    [InlineData(false, WhenItAsks.PerProject)]
    [InlineData(false, WhenItAsks.Never)]
    public void WhenItAsks_LeavesPrivateKeysAlone(bool isAlone, WhenItAsks when)
    {
        FreePrivateKeys(isAlone);
        Change(Page(isAlone).Ask(WhenItAsks.Never));
        Change(Page(isAlone).Answer(Page(isAlone).CanUse().Single(row => Word.Join(row.Name) == "Development"), AccessRule.Ask, null));
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Get(AccessActions.Commands, "dev", _privateKey), Get(AccessActions.Commands, "production", _privateKey)));
        Change(Page(isAlone).Ask(when));
        Assert.Equal(when, Page(isAlone).When());
        Assert.Equal((AccessRule.Ask, AccessRule.Allow), (Get(AccessActions.Commands, "dev", _privateKey), Get(AccessActions.Commands, "production", _privateKey)));
    }

    [Theory]
    [InlineData(WhenItAsks.EveryTime)]
    [InlineData(WhenItAsks.PerProject)]
    [InlineData(WhenItAsks.Never)]
    public void WhenOneAgentAsks_LeavesThePrivateKeysAllAgentsHave(WhenItAsks when)
    {
        FreePrivateKeys(isAlone: true);
        Change(Page(isAlone: false).Ask(when));
        Assert.Equal(when, Page(isAlone: false).When());
        Assert.Equal(AccessRule.Allow, Get(AccessActions.Commands, "dev", _privateKey));
    }

    [Fact]
    public void WhereNoWayFits_TheSentencesGivenComeBack()
    {
        FreePrivateKeys(isAlone: true);
        Change(Page().Add(Vault with { Item = _login.Item }, AccessRule.Ask, null));
        var kept = _vault.Current.Sentences;
        Assert.Same(kept, Page(isAlone: false).Ask(WhenItAsks.EveryTime)(_vault.Current));
        Assert.NotSame(kept, Page(isAlone: false).Ask(WhenItAsks.PerProject)(_vault.Current));

        var (row, isOfAllAgents) = Page(isAlone: false).InTheWay(Page(isAlone: false).Ask(WhenItAsks.EveryTime))!.Value;
        Assert.Equal(("Northwind", AccessRule.Ask, true), (Word.Join(row.Name), row.Answer, isOfAllAgents));
        Assert.Null(Page(isAlone: false).InTheWay(access => access.Sentences));
    }

    [Theory]
    [InlineData(AskedFor.Trash)]
    [InlineData(AskedFor.Rename)]
    [InlineData(AskedFor.Edit)]
    [InlineData(AskedFor.MoveIn)]
    [InlineData(AskedFor.Expire)]
    public void TheRowForTrash_CoversWhatItNames(AskedFor asked)
    {
        var row = Page().Doing(AccessActions.Edit)[0];
        Assert.Equal("Move to Trash", Word.Join(row.Name));
        Change(Page().Answer(row, AccessRule.Allow, null));
        Assert.Equal(asked == AskedFor.Trash ? AccessRule.Allow : AccessRule.Ask, Ask(asked).Decide(_vault.Current, _now).Answer);
    }

    [Fact]
    public void SavingOverAKeyThatIsThere_Asks()
    {
        Change(Page().Answer(Page().Doing(AccessActions.Save)[0], AccessRule.Allow, null));
        AskedKey[] sent = [_dev, _dev with { Item = null }];

        foreach (var key in sent)
        {
            foreach (var hasValue in new bool?[] { true, null })
            {
                var over = Ask(AskedFor.Save) with { Keys = [key], KeyHasValue = hasValue };
                Assert.Equal(AccessRule.Ask, over.Decide(_vault.Current, _now).Answer);
                Assert.Null(AgentYes.First(over, _vault, _now));
            }

            Assert.Equal(AccessRule.Allow, (Ask(AskedFor.Save) with { Keys = [key], KeyHasValue = false }).Decide(_vault.Current, _now).Answer);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public void SavingOnNever_IsRefusedWhateverTheKeyHolds(bool? hasValue)
    {
        Change(Page().Answer(Page().Doing(AccessActions.Save)[0], AccessRule.Block, null));

        foreach (var key in new[] { _dev, _dev with { Item = null } })
        {
            Assert.Equal(AccessRule.Block, (Ask(AskedFor.Save) with { Keys = [key], KeyHasValue = hasValue }).Decide(_vault.Current, _now).Answer);
        }
    }

    /// <summary>A save over a key that has a value replaces it, so Never on replacing holds though saving is allowed.</summary>
    [Fact]
    public void ReplacingOnNever_IsRefusedThoughSavingIsAllowed()
    {
        Change(Page().Answer(Page().Doing(AccessActions.Save)[0], AccessRule.Allow, null));
        _vault.Keep(_vault.Current.With(new AccessSentence("never", _claude, AccessActions.Replace, new AccessPlace { Vault = _vault.Current.Vault }, null, AccessRule.Block)));

        Assert.Equal(AccessRule.Block, Saves(true));
        Assert.Equal(AccessRule.Block, Saves(null));
        Assert.Equal(AccessRule.Allow, Saves(false));

        AccessRule Saves(bool? hasValue) => (Ask(AskedFor.Save) with { Keys = [_dev], KeyHasValue = hasValue }).Decide(_vault.Current, _now).Answer;
    }

    [Theory]
    [InlineData(AskedFor.Make)]
    [InlineData(AskedFor.Add)]
    [InlineData(AskedFor.Replace)]
    public void MakingAndReplacing_AskWhateverIsSaid(AskedFor asked)
    {
        _vault.Keep(Page().See(SeenChoice.Everything)(_vault.Current));

        foreach (var who in new[] { _claude, Who.AllAgents })
        {
            foreach (var place in new[] { Vault, AccessPlace.Everywhere, In("dev"), In("dev", true), Vault with { InSight = true }, Vault with { Item = _dev.Item } })
            {
                Say(who, AccessActions.Use | AccessActions.Make | AccessActions.Replace | AccessActions.Save | AccessActions.Edit, place, null, AccessRule.Allow);
                Assert.Equal(AccessRule.Ask, Ask(asked).Decide(_vault.Current, _now).Answer);
            }
        }
    }

    /// <summary>In whatever state a few choices leave a page, each answer it offers is one the row then has.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void EveryAnswerOffered_IsTaken(bool isAlone, bool isFree)
    {
        _vault.Keep(Page(isAlone).See(SeenChoice.Everything)(_vault.Current));
        var empty = _vault.Current.Sentences;
        List<string> idle = [];
        var tried = 0;

        for (var seed = 0; seed < 30; seed++)
        {
            Random random = new(seed);
            _vault.Keep(empty);

            if (isFree)
            {
                Change(Page(isAlone).Answer(Page(isAlone).CanUse()[^1], AccessRule.Allow, null));
            }

            for (var step = 0; step < 3; step++)
            {
                var at = new[] { "dev", "production", "blog", "login" }[random.Next(4)];
                var answer = new[] { AccessRule.Allow, AccessRule.Ask, AccessRule.Block }[random.Next(3)];

                switch (random.Next(4))
                {
                    case 0: Change(Page(isAlone).Add(at == "login" ? Vault with { Item = _login.Item } : In(at), answer, null)); break;
                    case 1: Change(Page(isAlone).Answer(Page(isAlone).CanUse()[^(2 + random.Next(3))], answer, null)); break;
                    case 2: Change(Page(isAlone).Ask(new[] { WhenItAsks.EveryTime, WhenItAsks.PerProject, WhenItAsks.Never }[random.Next(3)])); break;
                    default: if (AgentYes.Sizes(Ask(AskedFor.Command, at), _vault, _now).Count > 0) { Give(AskedFor.Command, at); } break;
                }
            }

            var start = _vault.Current.Sentences;
            var held = Held();

            foreach (var row in Page(isAlone).CanUse())
            {
                foreach (var (answer, end) in new[] { (AccessRule.Allow, AccessEnd.AtLock), (AccessRule.Allow, null), (AccessRule.Ask, null), (AccessRule.Block, (AccessEnd?)null) })
                {
                    _vault.Keep(start);
                    Change(Page(isAlone).Answer(row, answer, end));
                    tried++;
                    var same = Page(isAlone).CanUse().FirstOrDefault(other => other.Key == row.Key);

                    if (same is null ? answer != AccessRule.Ask : same.Answer != answer || (answer == AccessRule.Allow && same.End != end))
                    {
                        idle.Add($"{held}: [{Word.Join(row.Name)}: {row.AnswerWords} {row.Except}] to {answer} {(end is null ? "" : "until lock")} gives {(same is null ? "no row" : $"{same.AnswerWords} {same.Except} {same.EndWords(_now)}")}");
                    }
                }
            }

            foreach (var when in new[] { WhenItAsks.EveryTime, WhenItAsks.PerProject, WhenItAsks.Never })
            {
                _vault.Keep(start);
                Change(Page(isAlone).Ask(when));
                tried++;

                if (Page(isAlone).When() != when)
                {
                    idle.Add($"{held}: when {when} gives {Page(isAlone).When()}");
                }
            }
        }

        Assert.True(idle.Count == 0, $"{idle.Count} of {tried}: " + string.Join(" // ", idle.Where((_, index) => index % Math.Max(1, idle.Count / 5) == 0).Take(5)));
    }

    private string Held() => string.Join(" + ", _vault.Current.Sentences.Access.Where(s => !s.IsDefault).Select(s => $"{s.Who.Name ?? "all"} {s.Actions} {string.Join(' ', SettingWords.Place(s.Place).Select(w => w.Text))} {s.Kind?.Token} {s.Answer}"));

    /// <summary>A change is made to the settings it is given, so what was kept since the page was read stays.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AChange_KeepsWhatCameAfterThePageWasRead(bool isAlone)
    {
        _vault.Keep(Page(isAlone).See(SeenChoice.Everything)(_vault.Current));
        var empty = _vault.Current.Sentences;
        List<string> lost = [];

        for (var seed = 0; seed < 40; seed++)
        {
            Random random = new(seed);
            _vault.Keep(empty);

            for (var step = 0; step < 4; step++)
            {
                Say(random.Next(2) == 0 ? _claude : Who.AllAgents, AccessActions.Use, new[] { Vault, In("dev"), In("dev", true), Vault with { InSight = true }, Vault with { Item = _dev.Item } }[random.Next(5)],
                    random.Next(3) == 0 ? _privateKey : null, new[] { AccessRule.Allow, AccessRule.Ask, AccessRule.Block }[random.Next(3)]);
            }

            AgentAccessPage page = new(new Older(_vault, _vault.Current), _claude, isAlone, _now, _ => "Northwind");
            var rows = page.CanUse();
            Say(Who.Agent("Cursor"), AccessActions.Use, In("blog"), null, AccessRule.Block);
            var later = _vault.Current.Sentences.Access.Single(sentence => sentence.Who == Who.Agent("Cursor")).Id;

            foreach (var row in rows)
            {
                foreach (var answer in new[] { AccessRule.Allow, AccessRule.Ask, AccessRule.Block })
                {
                    if (!page.Answer(row, answer, null)(_vault.Current).Access.Any(sentence => sentence.Id == later))
                    {
                        lost.Add($"{Held()}: {Word.Join(row.Name)} to {answer}");
                    }
                }
            }
        }

        Assert.True(lost.Count == 0, $"{lost.Count}: " + string.Join(" // ", lost.Take(3)));
    }

    private sealed class Older(IAccessReader reader, LinkedAccess current) : IAccessReader
    {
        public LinkedAccess Current => current;

        public IReadOnlyList<AskedPlace> Places => reader.Places;

        public LinkedAccess Read(AccessSentences sentences) => reader.Read(sentences);
    }
}
