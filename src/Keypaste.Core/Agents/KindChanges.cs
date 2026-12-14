namespace Keypaste.Core.Agents;

/// <summary>Fields of one item that a change of its kind moves from one fixed type to another, since a card's and an identity's own fields have fixed types.</summary>
/// <param name="From">The type that decides them now.</param>
/// <param name="To">The type the new kind gives them.</param>
/// <param name="Fields">The fields' names, in the item's order.</param>
public sealed record TypeMove(FieldType From, FieldType To, IReadOnlyList<string> Fields)
{
    /// <summary>The projects the item's tags put it in, which rules for a project weigh.</summary>
    public IReadOnlyList<string> Projects { get; init; } = [];
}

/// <summary>Who a type move gives a field more freely: every agent, or one agent by its own rule.</summary>
/// <param name="Agent">The agent's name, or null for every agent.</param>
/// <param name="Before">The rule its requests for the fields are decided by now.</param>
/// <param name="After">The rule after the move, which releases more freely.</param>
public sealed record LooserRule(string? Agent, AccessRule Before, AccessRule After);

/// <summary>What changing an item's kind does to how agents' rules decide its fields, since a card's and an identity's own fields have fixed types.</summary>
public static class KindChanges
{
    /// <summary>The fields a change to <paramref name="to"/> moves between types.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <param name="to">The kind it is changed to.</param>
    /// <returns>Each move once, its fields named, empty when no field changes type or no item answers to the name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public static IReadOnlyList<TypeMove> Moves(Vault vault, EntryName name, ItemKind to)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(name);

        if (vault.Find(name) is not { } entry)
        {
            return [];
        }

        var projects = ProjectTag.ProjectsOf(vault.Tags(name) ?? []);

        return
        [
            .. (vault.Fields(name) ?? [])
                .Select(field => (field.Name, From: FieldTypes.OfRequest(field.Name, entry.Kind, field.Type, field.IsProtected), To: FieldTypes.OfRequest(field.Name, to, field.Type, field.IsProtected)))
                .Where(moved => moved.From != moved.To)
                .GroupBy(moved => (moved.From, moved.To))
                .Select(moved => new TypeMove(moved.Key.From, moved.Key.To, [.. moved.Select(field => field.Name)]) { Projects = projects }),
        ];
    }

    /// <summary>Who the move releases its fields to more freely: every agent, and each agent whose own rules decide it.</summary>
    /// <param name="move">The move.</param>
    /// <param name="rules">This computer's rules.</param>
    /// <returns>Each rule that frees up, every agent's first; empty when the move gives no agent more.</returns>
    /// <remarks>An item's remembered answer decides a field whatever its type, so it neither tightens nor frees with the move.</remarks>
    public static IReadOnlyList<LooserRule> Loosened(TypeMove move, AgentRules rules)
    {
        ArgumentNullException.ThrowIfNull(move);
        ArgumentNullException.ThrowIfNull(rules);

        List<LooserRule> looser = [];

        foreach (var agent in rules.Agents.Select(known => (string?)known.Name).Prepend(null))
        {
            var before = rules.Decide(agent, null, string.Empty, move.From, move.Projects);
            var after = rules.Decide(agent, null, string.Empty, move.To, move.Projects);

            // An agent is named only where its own rules decide, so every agent's line speaks for the rest.
            if (before.IsStricterThan(after) && (agent is null || rules.Rules.Any(rule => string.Equals(rule.Agent, agent, StringComparison.Ordinal))))
            {
                looser.Add(new LooserRule(agent, before.Rule, after.Rule));
            }
        }

        return looser;
    }

    /// <summary>What a confirmation says about one move and who it frees up for, naming fields and rules, never a value.</summary>
    /// <param name="move">The move.</param>
    /// <param name="looser">Who it releases more freely to, as <see cref="Loosened"/> gives them.</param>
    /// <returns>One sentence.</returns>
    public static string Describe(TypeMove move, IReadOnlyList<LooserRule> looser)
    {
        ArgumentNullException.ThrowIfNull(move);
        ArgumentNullException.ThrowIfNull(looser);

        var who = string.Join("; ", looser.Select(rule => $"{rule.Agent ?? "every agent"}: {rule.Before} becomes {rule.After}"));
        return $"{string.Join(", ", move.Fields)} move from {FieldTypes.Words(move.From)} to {FieldTypes.Words(move.To)}, which agents' rules release more freely ({who}).";
    }
}
