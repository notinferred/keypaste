namespace Keypaste.Core.Agents;

/// <summary>Fields of one item that a change of its kind moves from one category of agents' rules to another.</summary>
/// <param name="From">The category they are in now.</param>
/// <param name="To">The category the new kind puts them in.</param>
/// <param name="Fields">The fields' names, in the item's order.</param>
public sealed record CategoryMove(FieldCategory From, FieldCategory To, IReadOnlyList<string> Fields);

/// <summary>Who a category move gives a field more freely: every agent by Settings, or one agent by its own rule.</summary>
/// <param name="Agent">The agent's name, or null for every agent by Settings.</param>
/// <param name="Before">The rule its requests for the fields are decided by now.</param>
/// <param name="After">The rule after the move, which releases more freely.</param>
public sealed record LooserRule(string? Agent, CategoryRule Before, CategoryRule After);

/// <summary>What changing an item's kind does to how agents' rules decide its fields, since a card's or an identity's protected fields are their own category.</summary>
public static class KindChanges
{
    /// <summary>The fields a change to <paramref name="to"/> moves between categories.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="name">The item.</param>
    /// <param name="to">The kind it is changed to.</param>
    /// <returns>Each move once, its fields named, empty when no field changes category or no item answers to the name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public static IReadOnlyList<CategoryMove> Moves(Vault vault, EntryName name, ItemKind to)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(name);

        if (vault.Find(name) is not { } entry)
        {
            return [];
        }

        var tags = vault.Tags(name) ?? [];

        return
        [
            .. (vault.Fields(name) ?? [])
                .Select(field => (field.Name, From: FieldCategories.Of(field.Name, tags, entry.Kind, field.IsProtected), To: FieldCategories.Of(field.Name, tags, to, field.IsProtected)))
                .Where(moved => moved.From != moved.To)
                .GroupBy(moved => (moved.From, moved.To))
                .Select(moved => new CategoryMove(moved.Key.From, moved.Key.To, [.. moved.Select(field => field.Name)])),
        ];
    }

    /// <summary>Who the move releases its fields to more freely: every agent when Settings does, and each agent whose own rule does.</summary>
    /// <param name="move">The move.</param>
    /// <param name="rules">This computer's rules.</param>
    /// <returns>Each rule that frees up, Settings' first; empty when the move gives no agent more.</returns>
    /// <remarks>An item's remembered answer decides a field whatever its category, so it neither tightens nor frees with the move.</remarks>
    public static IReadOnlyList<LooserRule> Loosened(CategoryMove move, AgentRules rules)
    {
        ArgumentNullException.ThrowIfNull(move);
        ArgumentNullException.ThrowIfNull(rules);

        List<LooserRule> looser = [];

        if (Freedom(rules.RuleFor(move.To)) > Freedom(rules.RuleFor(move.From)))
        {
            looser.Add(new LooserRule(null, rules.RuleFor(move.From), rules.RuleFor(move.To)));
        }

        foreach (var agent in rules.Agents.Select(known => known.Name))
        {
            CategoryRule Decided(FieldCategory category) => rules.Decide(agent, null, string.Empty, category).Rule;

            if ((rules.RuleFor(agent, move.From) is not null || rules.RuleFor(agent, move.To) is not null)
                && Freedom(Decided(move.To)) > Freedom(Decided(move.From)))
            {
                looser.Add(new LooserRule(agent, Decided(move.From), Decided(move.To)));
            }
        }

        return looser;
    }

    /// <summary>What a confirmation says about one move and who it frees up for, naming fields and rules, never a value.</summary>
    /// <param name="move">The move.</param>
    /// <param name="looser">Who it releases more freely to, as <see cref="Loosened"/> gives them.</param>
    /// <returns>One sentence.</returns>
    public static string Describe(CategoryMove move, IReadOnlyList<LooserRule> looser)
    {
        ArgumentNullException.ThrowIfNull(move);
        ArgumentNullException.ThrowIfNull(looser);

        var who = string.Join("; ", looser.Select(rule => $"{rule.Agent ?? "every agent"}: {rule.Before} becomes {rule.After}"));
        return $"{string.Join(", ", move.Fields)} move from {FieldCategories.Shown(move.From)} to {FieldCategories.Shown(move.To)}, which agents' rules release more freely ({who}).";
    }

    // How freely a rule releases: Block never, Ask once a person answers, Allow without asking.
    private static int Freedom(CategoryRule rule) => rule switch
    {
        CategoryRule.Block => 0,
        CategoryRule.Ask => 1,
        _ => 2,
    };
}
