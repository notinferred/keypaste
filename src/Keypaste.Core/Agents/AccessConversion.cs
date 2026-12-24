namespace Keypaste.Core.Agents;

/// <summary>What today's settings leave behind once access is written as sentences: what the person blocked or hid. Everything else asks, or starts as a new person's does.</summary>
/// <remarks>
/// A choice the file holds is kept even where it repeats a default. Every agent's run is written only while it is on, and keypaste 1.0.0
/// wrote an agent's own run the same whether it was off or following, so an off in either can't be told from never turned on and leaves nothing.
/// </remarks>
public static class AccessConversion
{
    // What a rule decided: the value in the conversation and in a command, and a web request is one more way to use it.
    private const AccessActions _ruled = AccessActions.Read | AccessActions.Use;

    /// <summary>The sentences for one vault's rules, over the defaults: a never for each Block, and an ask wherever another rule won over one.</summary>
    /// <param name="rules">The rules, as this vault reads them.</param>
    /// <param name="vault">The vault's key, which its own rules are written for.</param>
    /// <param name="kindsOf">Each kind a request for an item's field is decided as, by the item's UUID and the field; none when it is gone.</param>
    /// <returns>The sentences; the same rules always give the same IDs.</returns>
    public static AccessSentences Convert(AgentRules rules, string vault, Func<string, RequestSubject, IReadOnlyList<RuledType>> kindsOf)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(kindsOf);
        ArgumentException.ThrowIfNullOrEmpty(vault);

        return AccessSentences.Defaults with
        {
            Access =
            [
                .. AccessSentences.Defaults.Access,
                .. Kept(rules.Rules).Select(rule => Says(rule.Agent, _ruled, new AccessPlace { Vault = rule.ThisVault ? vault : null, Project = rule.Project }, rule.Type, rule.Rule)),
                .. rules.Answers
                    .Where(answer => answer.Rule == AccessRule.Block)
                    .Select(answer => Says(answer.Agent, _ruled, new AccessPlace { Item = answer.Item, Field = answer.Field }, null, AccessRule.Block)),
                .. rules.Answers
                    .Where(answer => answer.Rule == AccessRule.Allow && !rules.Answers.Any(block => IsBlockOver(block, answer)))
                    .SelectMany(answer => kindsOf(answer.Item, answer.Field).Where(kind => IsUnderABlock(rules.Rules, answer.Agent, kind)).Distinct()
                        .Select(kind => Says(answer.Agent, _ruled, new AccessPlace { Item = answer.Item, Field = answer.Field }, kind, AccessRule.Ask))),
                .. rules.Agents
                    .Where(agent => agent.Run == false)
                    .Select(agent => Says(agent.Name, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Block)),
            ],
        };
    }

    /// <summary>What an agent sees where its AI tool's settings narrow it: the same patterns, in the same vaults.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="patterns">Its <c>--expose</c> patterns, none when it was given none.</param>
    /// <param name="vaults">The keys of the only vaults it reaches, none when nothing limits them.</param>
    /// <returns>The sentences, none where neither narrows anything; what they don't show, the agent can only ask for by describing it.</returns>
    /// <exception cref="ArgumentException">A pattern is not one, which refuses the agent today as well.</exception>
    public static IReadOnlyList<SightSentence> Seen(string agent, IReadOnlyList<string> patterns, IReadOnlyList<string> vaults)
    {
        ArgumentException.ThrowIfNullOrEmpty(agent);
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(vaults);

        if (!EntryExposure.TryCreate(patterns, out var exposure, out var error) || !EntryExposure.TryCreate([EntryExposure.DoubleStar], out var everything, out error))
        {
            throw new ArgumentException(error, nameof(patterns));
        }

        var isNarrower = patterns.Count > 0 && !exposure.Covers(everything) && !patterns.SequenceEqual([EntryExposure.DefaultGlob], StringComparer.Ordinal);

        if (!isNarrower && vaults.Count == 0)
        {
            return [];
        }

        IEnumerable<AccessPlace> shown = isNarrower ? patterns.Distinct(StringComparer.Ordinal).Select(pattern => new AccessPlace { Pattern = pattern }) : [new AccessPlace { Stages = StageKind.Any }];
        string?[] within = vaults.Count == 0 ? [null] : [.. vaults.Distinct(StringComparer.Ordinal)];

        return
        [
            Sees(agent, AccessPlace.Everywhere, Sight.Unlisted),
            .. within.SelectMany(vault => shown.Select(place => Sees(agent, place with { Vault = vault }, Sight.Shown))),
        ];
    }

    /// <summary>
    /// The rules to keep as sentences, each a Block or an Ask. Today the most specific rule decides, an agent's before a project's before a
    /// vault's before a type's, while a sentence sets aside only one it lies within. So where two rules overlap, what decides there is
    /// written for the overlap itself, unless the sentences around it already say so.
    /// </summary>
    private static List<TypeRule> Kept(IReadOnlyList<TypeRule> rules)
    {
        List<TypeRule> kept = [];

        foreach (var scope in Overlaps(rules).OrderBy(scope => scope.Specificity))
        {
            if (rules.Where(rule => Decides(rule, scope)).MaxBy(rule => rule.Specificity) is not { } deciding)
            {
                continue;
            }

            var answer = deciding.Rule == AccessRule.Block ? AccessRule.Block : AccessRule.Ask;

            if (Said(kept, scope) != answer || (answer == AccessRule.Block && deciding.SameScope(scope)))
            {
                kept.Add(scope with { Rule = answer });
            }
        }

        return kept;
    }

    /// <summary>What the sentences written so far answer throughout one scope, as <see cref="LinkedAccess"/> weighs them, or the defaults where none covers it.</summary>
    private static AccessRule Said(IReadOnlyList<TypeRule> kept, TypeRule scope)
    {
        var around = kept.Where(held => Holds(held, scope)).ToList();
        var own = around.Where(held => held.Agent is not null).ToList();

        if (own.Count > 0)
        {
            around.RemoveAll(held => held.Agent is null && (held.Rule != AccessRule.Block || own.Exists(mine => Holds(held, mine))));
        }

        var isRefused = around.Count == 0
            ? scope.Type is { NamedOnly: true }
            : around.Exists(held => held.Rule == AccessRule.Block && !around.Exists(other => other != held && Holds(held, other)));
        return isRefused ? AccessRule.Block : AccessRule.Ask;
    }

    /// <summary>Each rule's scope and each place two or more of them overlap, a rule for every type also as it meets the kinds an Allow or Ask of it leaves out.</summary>
    private static HashSet<TypeRule> Overlaps(IReadOnlyList<TypeRule> rules)
    {
        HashSet<TypeRule> scopes = [];
        IEnumerable<TypeRule> leftOut = rules.Any(rule => rule.Type is null && rule.Rule != AccessRule.Block)
            ? RuledType.All.Where(kind => kind.NamedOnly).Select(kind => new TypeRule(kind, null, ThisVault: false, null, AccessRule.Ask))
            : [];

        foreach (var scope in rules.Concat(leftOut).Select(rule => rule with { Rule = AccessRule.Ask }))
        {
            scopes.UnionWith([scope, .. scopes.Select(held => Overlap(held, scope)).OfType<TypeRule>()]);
        }

        return scopes;
    }

    private static TypeRule? Overlap(TypeRule one, TypeRule other) =>
        (one.Type is null || other.Type is null || one.Type == other.Type)
        && (one.Agent is null || other.Agent is null || string.Equals(one.Agent, other.Agent, StringComparison.Ordinal))
        && (one.Project is null || other.Project is null || string.Equals(one.Project, other.Project, StringComparison.Ordinal))
            ? new TypeRule(one.Type ?? other.Type, one.Agent ?? other.Agent, one.ThisVault || other.ThisVault, one.Project ?? other.Project, AccessRule.Ask)
            : null;

    /// <summary>Whether everything one scope covers lies within another.</summary>
    private static bool Holds(TypeRule wide, TypeRule scope) => Overlap(wide, scope) is { } overlap && overlap.SameScope(scope);

    private static bool Decides(TypeRule rule, TypeRule scope) =>
        Holds(rule, scope) && (rule.Type is not null || rule.Rule == AccessRule.Block || scope.Type is not { NamedOnly: true });

    private static bool IsBlockOver(RememberedAnswer block, RememberedAnswer answer) =>
        block.Rule == AccessRule.Block
        && string.Equals(block.Agent, answer.Agent, StringComparison.Ordinal)
        && string.Equals(block.Item, answer.Item, StringComparison.OrdinalIgnoreCase)
        && answer.Field.IsUnderBlockOf(block.Field);

    /// <summary>Whether an Always allow won over some Block, which it never did for a kind that must be named.</summary>
    private static bool IsUnderABlock(IReadOnlyList<TypeRule> rules, string agent, RuledType kind) =>
        !kind.NamedOnly
        && rules.Any(rule => rule.Rule == AccessRule.Block && (rule.Type is null || rule.Type == kind) && (rule.Agent is null || string.Equals(rule.Agent, agent, StringComparison.Ordinal)));

    private static AccessSentence Says(string? agent, AccessActions actions, AccessPlace place, RuledType? kind, AccessRule answer) =>
        new(IdOf(agent, $"{actions}", place, kind?.Token), agent, actions, place, kind, answer);

    private static SightSentence Sees(string agent, AccessPlace place, Sight sight) => new(IdOf(agent, "see", place, null), agent, place, sight);

    private static string IdOf(string? agent, string about, AccessPlace place, string? kind) =>
        System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', agent, about, place.Vault, place.Project, place.Stages, place.Item, place.Field?.Key, place.Pattern, kind))))[..16];
}
