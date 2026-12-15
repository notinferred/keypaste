using Keypaste.Core.Agents;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>What a page says agents get names the agent a rule gives the most, and a loosening names every agent it gives more to.</summary>
[Trait("Level", "Unit")]
public sealed class AgentRulesLoosestTests
{
    private static readonly AgentRules _two = AgentRules.Defaults with { Agents = [new KnownAgent("claude-code", null), new KnownAgent("cursor", null)] };

    [Fact]
    public void A_rule_for_one_agent_is_the_loosest_and_names_it()
    {
        var rules = _two.Setting(new TypeRule(new RuledType(FieldType.PrivateKey), "cursor", false, null, AccessRule.Allow), AccessRule.Allow, confirmed: true);

        var (decided, agent) = rules.LoosestFor(new RuledType(FieldType.PrivateKey), []);

        Assert.Equal((AccessRule.Allow, "cursor"), (decided.Rule, agent));
        Assert.Equal(AccessRule.Block, rules.ForTarget(new RuledType(FieldType.PrivateKey)).Rule);
    }

    [Fact]
    public void With_no_agents_rule_the_rule_for_every_agent_is_the_loosest()
    {
        var (decided, agent) = _two.LoosestFor(new RuledType(FieldType.Secret), []);

        Assert.Equal((AccessRule.Ask, (string?)null), (decided.Rule, agent));
    }

    /// <summary>Each agent a change gives more to is named, not only the first found; a change for every agent says every agent.</summary>
    [Fact]
    public void A_loosening_names_every_agent_it_gives_more_to()
    {
        // Both agents' own blocks for secrets end with the rule removed from each; one scope at a time names its one agent.
        var blocked = _two
            .Setting(new TypeRule(new RuledType(FieldType.Secret), "claude-code", false, null, AccessRule.Block), AccessRule.Block, confirmed: true)
            .Setting(new TypeRule(new RuledType(FieldType.Secret), "cursor", false, null, AccessRule.Block), AccessRule.Block, confirmed: true);
        Assert.Equal(["secrets: Block becomes Ask for cursor"], blocked.LoosenedBy(new TypeRule(new RuledType(FieldType.Secret), "cursor", false, null, AccessRule.Ask), null));

        var forEvery = _two.LoosenedBy(new TypeRule(new RuledType(FieldType.Secret), null, false, null, AccessRule.Allow), AccessRule.Allow);
        Assert.Equal(["Every agent will receive every secret value without asking (the value)"], forEvery);
    }
}
