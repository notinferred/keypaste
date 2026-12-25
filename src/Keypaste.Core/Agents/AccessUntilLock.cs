namespace Keypaste.Core.Agents;

/// <summary>What agents were allowed until the vault locks, apart from what they are allowed for longer.</summary>
public static class AccessUntilLock
{
    /// <summary>The agents that go unasked for something until the lock; a yes for all agents counts for each one connected.</summary>
    /// <param name="rules">The rules now.</param>
    /// <returns>Their names, in order.</returns>
    public static IReadOnlyList<string> Holders(AgentRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        var given = rules.Sentences.Access.Where(IsUntilLock).ToList();
        return [.. rules.Agents.Select(agent => agent.Name).Where(name => given.Exists(sentence => sentence.Who.Includes(Who.Agent(name)))).Order(StringComparer.Ordinal)];
    }

    /// <summary>How many things one agent alone is allowed beyond the lock.</summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="agent">The agent's name.</param>
    /// <param name="now">The time.</param>
    /// <returns>The count.</returns>
    public static int KeptBeyond(AgentRules rules, string agent, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return rules.Sentences.Access.Count(sentence => sentence is { Answer: AccessRule.Allow, IsDefault: false, HasEnded: false } && sentence.End != AccessEnd.AtLock && sentence.End?.HasPassed(now) != true && sentence.Who == Who.Agent(agent));
    }

    /// <summary>The rules once what one agent was allowed until the lock has ended; what it is allowed for longer stays.</summary>
    /// <param name="rules">The rules now.</param>
    /// <param name="agent">The agent's name.</param>
    /// <returns>The rules to keep.</returns>
    public static AgentRules Ended(AgentRules rules, string agent)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return rules with { Sentences = rules.Sentences with { Access = [.. rules.Sentences.Access.Where(sentence => !IsUntilLock(sentence) || !sentence.Who.Includes(Who.Agent(agent)))] } };
    }

    private static bool IsUntilLock(AccessSentence sentence) => sentence is { Answer: AccessRule.Allow, HasEnded: false } && sentence.End == AccessEnd.AtLock;
}
