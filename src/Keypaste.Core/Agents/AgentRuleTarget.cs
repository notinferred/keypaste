namespace Keypaste.Core.Agents;

/// <summary>An agent's rule for one type as a terminal names it, <c>type=rule</c>, such as <c>secret=block</c> or <c>setup-key=block</c>.</summary>
public static class AgentRuleTarget
{
    /// <summary>The words a rule is named by: <c>ask</c>, <c>block</c>, or <c>every</c> to remove the agent's own rule so a less specific one decides.</summary>
    public const string Rules = "ask|block|every";

    /// <summary>Reads a target.</summary>
    /// <param name="target">The text.</param>
    /// <param name="type">The type it names, by <see cref="RuledType.Token"/>.</param>
    /// <param name="rule">Ask, Block, or null to remove the rule.</param>
    /// <returns>Whether the text names a type and one of <see cref="Rules"/>.</returns>
    public static bool TryParse(string target, out RuledType type, out AccessRule? rule)
    {
        ArgumentNullException.ThrowIfNull(target);

        rule = null;
        var equals = target.IndexOf('=', StringComparison.Ordinal);

        if (equals < 0 || !RuledType.TryParse(target[..equals], out type))
        {
            type = default;
            return false;
        }

        (var known, rule) = target[(equals + 1)..] switch
        {
            "ask" => (true, AccessRule.Ask),
            "block" => (true, AccessRule.Block),
            "every" => (true, (AccessRule?)null),
            _ => (false, null),
        };

        return known;
    }

    /// <summary>The rules with a target applied by <see cref="AgentRules.Narrowing"/> for one agent's own rule.</summary>
    /// <param name="rules">The rules that hold.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="target">The target.</param>
    /// <returns>The new rules.</returns>
    /// <exception cref="ArgumentException">The target is not one, or the change would release more without asking.</exception>
    public static AgentRules Apply(AgentRules rules, string agent, string target)
    {
        ArgumentNullException.ThrowIfNull(rules);

        return TryParse(target, out var type, out var rule)
            ? rules.Narrowing(new TypeRule(type, agent, ThisVault: false, Project: null, AccessRule.Ask), rule)
            : throw new ArgumentException($"a rule is a type and {Rules}, such as secret=block; types: {string.Join(", ", RuledType.All.Select(ruled => ruled.Token))}");
    }
}
