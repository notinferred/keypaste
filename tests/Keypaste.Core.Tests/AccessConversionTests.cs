using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>Converted rules answer as the rules they came from do, over generated settings asked through <see cref="AgentRules"/> itself.</summary>
[Trait("Level", "Unit")]
public sealed class AccessConversionTests
{
    private const string _vault = "v1";
    private const string _item = "00000000000000000000000000000001";
    private const string _otherItem = "00000000000000000000000000000002";
    private const string _field = "API_KEY";

    private static readonly string[] _named = ["claude-code", "codex", "never-mentioned"];
    private static readonly string[] _projects = ["shop", "blog", "unmentioned"];

    [Fact]
    public void Defaults_ConvertToNoSentences()
    {
        Assert.Empty(AccessConversion.Convert(AgentRules.Defaults with { EveryAgentRuns = true }, _vault).Written);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void GeneratedSettings_GiveTheSameAnswers(int seed)
    {
        var random = new Random(seed);
        var answers = new HashSet<(AccessActions, AccessRule)>();

        for (var round = 0; round < 250; round++)
        {
            var rules = Generated(random);
            var converted = AccessConversion.Convert(rules, _vault);

            foreach (var (request, projects) in Requests(_projects.Select(project => new[] { project }).Prepend([])))
            {
                var today = Today(rules, request, projects);
                Assert.True(today == converted.Decide(request), $"{today} became {converted.Decide(request)} for {request} under {Written(rules)}");
                answers.Add((request.Action, today));
            }

            // Another vault has none of this one's rules.
            var elsewhere = rules.Read([.. rules.Rules.Where(rule => !rule.ThisVault)], rules.Records, rules.RecordsFull, rules.Answers, rules.Picks);

            foreach (var (request, projects) in Requests([["shop"]]))
            {
                Assert.Equal(Today(elsewhere, request, projects), converted.Decide(request with { Vault = "v2" }));
            }
        }

        // Every answer either action can give was compared.
        Assert.Equal(5, answers.Count);
    }

    /// <summary>Today the weightier or earlier rule wins there; the strictest does now, so an answer can only tighten.</summary>
    [Fact]
    public void AnItemInTwoProjectsWhoseRulesDisagree_IsNeverAnsweredLooser()
    {
        var random = new Random(5);
        var tightened = 0;

        for (var round = 0; round < 1500; round++)
        {
            var rules = Generated(random);
            var converted = AccessConversion.Convert(rules, _vault);

            foreach (var (request, projects) in Requests([["shop", "blog"]]))
            {
                var (today, now) = (DecidedRule.Strictness(Today(rules, request, projects)), DecidedRule.Strictness(converted.Decide(request)));
                Assert.True(now >= today, $"{today} became {now} for {request} under {Written(rules)}");
                tightened += now > today ? 1 : 0;
            }
        }

        Assert.True(tightened > 0);
    }

    /// <summary>One project's rule that repeats a wider answer still counts for an item another project's rule loosens.</summary>
    [Theory]
    [InlineData(FieldType.PrivateKey, AccessRule.Block)]
    [InlineData(FieldType.Secret, AccessRule.Ask)]
    public void AProjectRuleThatRepeatsTheDefault_StillHoldsForAnItemInTwoProjects(FieldType type, AccessRule first)
    {
        var kind = new RuledType(type);
        var rules = AgentRules.Defaults
            .Setting(new TypeRule(kind, null, ThisVault: false, "shop", AccessRule.Ask), first, confirmed: true)
            .Setting(new TypeRule(kind, null, ThisVault: false, "blog", AccessRule.Ask), AccessRule.Allow, confirmed: true);
        var request = new AccessRequest("codex", AccessActions.Read, _vault, _item, _field, kind, [new("shop", "dev", IsMarked: false), new("blog", "dev", IsMarked: false)]);

        Assert.Equal(first, Today(rules, request, ["shop", "blog"]));
        Assert.Equal(first, AccessConversion.Convert(rules, _vault).Decide(request));
    }

    [Fact]
    public void AnAnswerForTheCurrentCode_SaysNothingOfAFieldNamedTotpInACommand()
    {
        var secret = new RuledType(FieldType.Secret);
        var rules = (AgentRules.Defaults with { EveryAgentRuns = true })
            .Setting(new TypeRule(secret, null, ThisVault: false, null, AccessRule.Ask), AccessRule.Block, confirmed: true)
            .Remembering(new RememberedAnswer("codex", _item, CredentialFields.Totp, AccessRule.Allow), confirmed: true);
        var request = new AccessRequest("codex", AccessActions.Commands, _vault, _item, CredentialFields.Totp, secret, []);

        Assert.Equal(AccessRule.Block, rules.DecideHeld("codex", _item, CredentialFields.Totp, FieldType.Secret, []).Rule);
        Assert.Equal(AccessRule.Block, AccessConversion.Convert(rules, _vault).Decide(request));
    }

    private static IEnumerable<(AccessRequest Request, string[] Projects)> Requests(IEnumerable<string[]> memberships) =>
        from projects in memberships
        from production in new[] { false, true }
        from agent in _named.Prepend(null)
        from item in new[] { _item, _otherItem }
        from kind in RuledType.All
        from action in new[] { AccessActions.Read, AccessActions.Commands }
        where projects.Length > 0 || !production
        select (new AccessRequest(agent, action, _vault, item, _field, kind, [.. projects.Select(project => new KeyStage(project, production ? "prod" : "dev", production))]), projects);

    /// <summary>Today's answer: the rules', asked for all the same in production, and for a command asked or refused, never unasked.</summary>
    private static AccessRule Today(AgentRules rules, AccessRequest request, string[] projects)
    {
        var decided = request.Kind.Type == FieldType.OneTimeCode
            ? CodeOrSetupKey(rules, request, projects)
            : rules.Decide(request.Agent, request.Item, request.Field, request.Kind.Type, projects).Rule;

        return (request.Action, decided) switch
        {
            (_, AccessRule.Block) => AccessRule.Block,
            (AccessActions.Commands, _) => rules.Runs(request.Agent) ? AccessRule.Ask : AccessRule.Block,
            (_, AccessRule.Allow) when request.IsProduction => AccessRule.Ask,
            _ => decided,
        };
    }

    // AgentRules weighs a code and its setup key together, so each alone is its rule, under the answer kept for the field.
    private static AccessRule CodeOrSetupKey(AgentRules rules, AccessRequest request, string[] projects) =>
        rules.Answers.FirstOrDefault(answer => answer.Agent == request.Agent && answer.Item == request.Item && answer.Field == request.Field) is { } kept
        && (kept.Rule == AccessRule.Block || !request.Kind.NamedOnly)
            ? kept.Rule
            : rules.ForTarget(request.Kind, request.Agent, projects).Rule;

    private static AgentRules Generated(Random random)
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
            ? rules.Remembering(new RememberedAnswer(_named[random.Next(2)], _item, _field, random.Next(2) == 0 ? AccessRule.Allow : AccessRule.Block), confirmed: true)
            : rules;
    }

    private static string Written(AgentRules rules) =>
        $"runs {rules.EveryAgentRuns}; {string.Join("; ", rules.Rules.Select(rule => $"{rule.Scope} = {rule.Rule}"))}; {string.Join("; ", rules.Answers)}";
}
