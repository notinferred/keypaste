using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>A setting an agent suggests: its card's rows, the sentences the person's press keeps and the line in Activity say one thing, and the engine then answers so.</summary>
[Trait("Level", "Integration")]
public sealed class AgentSuggestionTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 12, 24, 14, 20, 0, TimeSpan.Zero);
    private static readonly Who _claude = Who.Agent("Claude Code");

    private readonly AccessVault _vault = new();

    public AgentSuggestionTests()
    {
        _vault.Key("shopfront", "dev", "PORT");
        _vault.Key("shopfront", "production", "PORT");
        _vault.Key("blog", "production", "TOKEN");
    }

    public void Dispose() => _vault.Dispose();

    [Theory]
    [InlineData(AccessRule.Allow, YesSize.Environment, "production", "Stop asking for shopfront production?", "Use: shopfront production keys|Answer: Without asking|Make new secrets: on|For: Claude Code|Until: keypaste locks", "Claude Code can without asking: use shopfront production keys, make new secrets too; until keypaste locks")]
    [InlineData(AccessRule.Block, YesSize.Environment, "production", "Never use shopfront production?", "Use: shopfront production keys|Answer: Never|For: Claude Code|Until: I remove it", "Claude Code can never: use shopfront production keys; until I remove it")]
    [InlineData(AccessRule.Allow, YesSize.Project, "dev", "Stop asking for shopfront?", "Use: shopfront, all environments|Answer: Without asking|Make new secrets: on|For: Claude Code|Until: keypaste locks", "Claude Code can without asking: use shopfront, all environments, make new secrets too; until keypaste locks")]
    [InlineData(AccessRule.Allow, YesSize.Production, null, "Stop asking for production?", "Use: Production keys, all projects|Answer: Without asking|Make new secrets: on|For: Claude Code|Until: keypaste locks", "Claude Code can without asking: use production keys, all projects, make new secrets too; until keypaste locks")]
    [InlineData(AccessRule.Block, YesSize.Development, null, "Never use development?", "Use: Development keys, all projects|Answer: Never|For: Claude Code|Until: I remove it", "Claude Code can never: use development keys, all projects; until I remove it")]
    public void What_the_card_says_is_what_the_engine_answers_and_what_Activity_keeps(AccessRule answer, YesSize size, string? environment, string question, string rows, string logged)
    {
        var suggestion = AgentSuggestion.Of(Ask(environment), answer, size);
        var terms = YesTerms.Of(suggestion.Yes, _vault, _now);
        Assert.Equal(question, AgentSuggestion.Question(terms));
        Assert.Equal(rows, string.Join('|', YesWords.Rows(terms, _now).Select(row => $"{row.Label}: {(row.IsOn is { } on ? on ? "on" : "off" : Word.Join(row.Value))}")));
        Assert.Equal("Asks", YesWords.Rows(terms, _now).Single(row => row.Part == YesPart.Answer).Was);
        Assert.Equal(logged, Word.Join(YesWords.Logged(terms, _now)));

        var before = Answers();
        _vault.Keep(terms);
        var after = Answers();

        foreach (var place in _vault.Places)
        {
            var covered = size switch
            {
                YesSize.Environment => place.Project == "shopfront" && place.Environment == environment,
                YesSize.Project => place.Project == "shopfront",
                YesSize.Production => place.Environment == "production",
                _ => place.Environment == "dev",
            };
            Assert.Equal(covered ? answer : before[place], after[place]);
        }
    }

    [Fact]
    public void An_answer_that_differs_inside_its_size_is_said_as_no_one_answer()
    {
        _vault.Keep(YesTerms.Of(AgentSuggestion.Of(Ask("dev"), AccessRule.Allow, YesSize.Environment).Yes, _vault, _now));
        var terms = YesTerms.Of(AgentSuggestion.Of(Ask("dev"), AccessRule.Block, YesSize.Project).Yes, _vault, _now);
        Assert.Null(terms.Was);
        Assert.Empty(YesWords.Rows(terms, _now).Single(row => row.Part == YesPart.Answer).Was);
    }

    [Fact]
    public void A_place_that_keeps_its_own_answer_is_named_as_left_out()
    {
        _vault.Keep(YesTerms.Of(AgentSuggestion.Of(Ask("production"), AccessRule.Block, YesSize.Environment).Yes, _vault, _now));
        var terms = YesTerms.Of(AgentSuggestion.Of(Ask(null), AccessRule.Allow, YesSize.Production).Yes, _vault, _now);
        Assert.Equal("except shopfront production", YesWords.Rows(terms, _now)[0].Except);
    }

    [Fact]
    public void It_must_say_which_project_or_environment_it_means()
    {
        Assert.Throws<ArgumentException>(() => AgentSuggestion.Of(Ask(null), AccessRule.Allow, YesSize.Environment));
        Assert.Throws<ArgumentException>(() => AgentSuggestion.Of(Ask("dev"), AccessRule.Allow, YesSize.Key));
        Assert.Throws<ArgumentException>(() => AgentSuggestion.Of(Ask("dev") with { For = AskedFor.Command }, AccessRule.Allow, YesSize.Environment));
    }

    private AgentAsk Ask(string? environment) =>
        new(_claude, "Claude Code", AskedFor.Setting, []) { In = environment is null ? null : _vault.Place("shopfront", environment), Reason = "You told me to stop asking." };

    private Dictionary<AskedPlace, AccessRule> Answers() => _vault.Places.ToDictionary(
        place => place,
        place => new AgentAsk(_claude, "Claude Code", AskedFor.Command, [new AskedKey("PORT", "PORT", null, RequestSubject.OfField("PORT"), new RuledType(FieldType.Secret))]) { In = place }.Decide(_vault.Current, _now).Answer);
}
