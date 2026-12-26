using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a person chose on a page or a card, held against what the engine answers once other choices follow.</summary>
[Trait("Level", "Integration")]
public sealed class AgentRowsThirdTests : IDisposable
{
    private const AccessActions _ruled = AccessActions.Read | AccessActions.Use;
    private static readonly Who _claude = Who.Agent("Claude Code");
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 14, 20, 0, TimeSpan.Zero);
    private static readonly RuledType _secret = new(FieldType.Secret);
    private static readonly RuledType _privateKey = new(FieldType.PrivateKey);
    private readonly AccessVault _vault = new();
    private readonly AskedKey _dev;
    private readonly AskedKey _production;
    private readonly AskedKey _blog;
    private readonly AskedKey _login;

    public AgentRowsThirdTests()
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

    private static readonly Who _cursor = Who.Agent("Cursor");

    private AccessRule Other() => _vault.Current.Request(_cursor, AccessActions.Commands, _production.Item!, _production.Field, _secret)!.Decide(_now).Answer;

    private string Held() => string.Join(" + ", _vault.Current.Sentences.Access.Where(s => !s.IsDefault).Select(s => $"{s.Who.Name ?? "all"} {s.Actions} {string.Join(' ', SettingWords.Place(s.Place).Select(w => w.Text))} {s.Kind?.Token} {s.Answer}"));

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    public void AnAnswerForPrivateKeys_LeavesProductionAsItWas(bool isAlone, int start)
    {
        if (start == 0)
        {
            Say(Who.AllAgents, _ruled, In("dev", true), null, AccessRule.Ask);
            Give(AskedFor.Command, "dev");
        }
        else
        {
            var by = start == 1 ? Who.AllAgents : _claude;
            Say(by, AccessActions.Use, In("dev", true), null, AccessRule.Block);
            Change(Page(isAlone).Add(In("dev"), AccessRule.Allow, null));
        }

        var before = (Get(AccessActions.Commands), Get(AccessActions.Commands, "production"), Other());
        Change(Page(isAlone).Answer(Page(isAlone).CanUse()[^1], AccessRule.Block, null));
        var after = (Get(AccessActions.Commands), Get(AccessActions.Commands, "production"), Other());
        Assert.True(before == after, $"{before} to {after}: {Held()}");
    }

    [Theory]
    [InlineData(true, AccessRule.Block)]
    [InlineData(true, AccessRule.Ask)]
    [InlineData(false, AccessRule.Block)]
    [InlineData(false, AccessRule.Ask)]
    public void AnAnswerForEverythingElse_LeavesProductionAsItWas(bool isAlone, AccessRule answer)
    {
        Say(_claude, AccessActions.Use, In("dev", true), null, AccessRule.Block);
        Change(Page(isAlone).Add(In("dev"), AccessRule.Allow, null));
        var before = (Get(AccessActions.Commands), Get(AccessActions.Commands, "production"), Other());
        Change(Page(isAlone).Answer(Page(isAlone).CanUse()[^2], answer, null));
        var after = (Get(AccessActions.Commands), Get(AccessActions.Commands, "production"), Other());
        Assert.True(before == after, $"{before} to {after}: {Held()}");
    }

    [Fact]
    public void AnAnswerForReading_LeavesUsingAsItWas()
    {
        _vault.Keep(Page().See(SeenChoice.Everything)(_vault.Current));
        Say(Who.AllAgents, _ruled, Vault with { Item = _login.Item }, _secret, AccessRule.Ask);
        Change(Page().Answer(Page().CanUse()[^2], AccessRule.Block, null));
        var before = Get(AccessActions.Commands, "login");
        Change(Page().Answer(Page().Doing(AccessActions.Read)[0], AccessRule.Block, null));
        Assert.True(before == Get(AccessActions.Commands, "login"), $"{before} to {Get(AccessActions.Commands, "login")}: {Held()}");
    }
}
