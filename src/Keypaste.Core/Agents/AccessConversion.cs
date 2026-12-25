using Keypaste.Core.Upgrades;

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
    /// <param name="known">The vault, whose ID the sentences name it by.</param>
    /// <param name="fields">Each field the vault holds and its kind now, a one-time code also as its setup key, those in Trash among them.</param>
    /// <param name="homes">The UUID of each item that may have held a stage's variables together before the upgrade gave each its own item, those in Trash among them.</param>
    /// <returns>The sentences; the same rules always give the same IDs.</returns>
    public static AccessSentences Convert(AgentRules rules, KnownVault known, IReadOnlyList<FieldKind> fields, IReadOnlyList<string> homes)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(homes);

        var vault = known.Id;
        var answers = Answers(rules.Answers, fields, homes);
        var kinds = fields.Concat(Recorded(rules, fields, homes)).Distinct().ToList();

        return AccessSentences.Defaults with
        {
            Vaults = [known],
            KeptKinds = [.. kinds.Where(held => IsKept(rules.Rules, held, fields))],
            Access =
            [
                .. AccessSentences.Defaults.Access,
                .. Kept(rules.Rules).Select(rule => Says(rule.Agent, Ruled(rule.Agent, rule.Rule), In(rule, vault, rules.Rules), rule.Type, rule.Rule)),
                .. answers
                    .Where(answer => answer.Rule == AccessRule.Block)
                    .Select(answer => Says(answer.Agent, _ruled, new AccessPlace { Vault = vault, Item = answer.Item, Field = answer.Field }, null, AccessRule.Block) with { OtherFields = Others(fields, answer) }),
                .. answers
                    .Where(answer => answer.Rule == AccessRule.Allow && !answers.Exists(block => IsBlockOver(block, answer)))
                    .SelectMany(answer => kinds.Where(held => SameItem(held.Item, answer.Item) && held.Field == answer.Field).Select(held => held.Kind).Distinct().Where(kind => IsUnderABlock(rules.Rules, answer.Agent, kind))
                        .Select(kind => Says(answer.Agent, Ruled(answer.Agent, AccessRule.Ask), new AccessPlace { Vault = vault, Item = answer.Item, Field = answer.Field }, kind, AccessRule.Ask))),
                .. rules.Agents
                    .Where(agent => agent.Run == false)
                    .Select(agent => Says(agent.Name, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Block)),
            ],
        };

        // An agent that may run nothing runs nothing where a rule asks either, which would be more exact than that.
        AccessActions Ruled(string? agent, AccessRule answer) =>
            answer == AccessRule.Ask && rules.Agents.Any(held => held.Run == false && string.Equals(held.Name, agent, StringComparison.Ordinal)) ? _ruled & ~AccessActions.Commands : _ruled;
    }

    /// <summary>What an agent sees of one vault where its AI tool's settings narrow it: the same patterns, or nothing.</summary>
    /// <param name="agent">The agent's name.</param>
    /// <param name="patterns">Its <c>--expose</c> patterns, none when it was given none.</param>
    /// <param name="vault">The vault's <see cref="KnownVault.Id"/>.</param>
    /// <param name="isReached">Whether those settings let it reach this vault.</param>
    /// <returns>The sentences, none where neither narrows anything; what they don't show, the agent can only ask for by describing it.</returns>
    /// <exception cref="ArgumentException">A pattern is not one, which refuses the agent today as well.</exception>
    public static IReadOnlyList<SightSentence> Seen(string agent, IReadOnlyList<string> patterns, string vault, bool isReached)
    {
        ArgumentException.ThrowIfNullOrEmpty(agent);
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentException.ThrowIfNullOrEmpty(vault);

        if (!EntryExposure.TryCreate(patterns, out var exposure, out var error) || !EntryExposure.TryCreate([EntryExposure.DoubleStar], out var everything, out error))
        {
            throw new ArgumentException(error, nameof(patterns));
        }

        var isNarrower = patterns.Count > 0 && !exposure.Covers(everything) && !patterns.SequenceEqual([EntryExposure.DefaultGlob], StringComparer.Ordinal);

        if (!isNarrower && isReached)
        {
            return [];
        }

        return
        [
            Sees(agent, AccessPlace.Everywhere, Sight.Unlisted),
            .. patterns.Distinct(StringComparer.Ordinal).Where(_ => isReached).Select(pattern => Sees(agent, In(pattern, vault), Sight.Shown)),
        ];
    }

    /// <summary>Where a rule holds. One in a project keeps to this vault, whose project of that name <see cref="LinkedAccess.Read"/> finds; every vault holds its own copy of a rule for them all.</summary>
    private static AccessPlace In(TypeRule rule, string vault, IReadOnlyList<TypeRule> rules) => new()
    {
        Vault = rule.ThisVault ? vault : null,
        Names = rule.Project is { } project ? new ProjectNames(project, null) { IsExpected = rules.Any(held => held.ThisVault && string.Equals(held.Project, project, StringComparison.Ordinal)) } : null,
    };

    private static AccessPlace In(string pattern, string vault) => EntryExposure.TryReadProject(pattern, out var project, out var stage, out var rest)
        ? new() { Vault = vault, Names = new ProjectNames(project, stage), Pattern = rest }
        : new() { Vault = vault, Pattern = pattern };

    /// <summary>
    /// The answers remembered for fields, one for a variable the upgrade gave its own item following it there. Where neither item is
    /// among the fields, the variable may come back as either, so both keep the answer.
    /// </summary>
    private static List<RememberedAnswer> Answers(IReadOnlyList<RememberedAnswer> remembered, IReadOnlyList<FieldKind> fields, IReadOnlyList<string> homes)
    {
        return [.. remembered.SelectMany(answer => OwnItem(answer) is not { } own ? [answer] : Holds(answer) || !Holds(own) ? [answer, own] : new[] { own }).Distinct()];

        bool Holds(RememberedAnswer answer) => fields.Any(held => SameItem(held.Item, answer.Item) && held.Field == answer.Field);

        RememberedAnswer? OwnItem(RememberedAnswer answer) =>
            !answer.Field.IsAttachment && SplitFrom(answer.Item, answer.Field) is { } own && (fields.Any(held => SameItem(held.Item, own)) || homes.Contains(answer.Item, StringComparer.OrdinalIgnoreCase)) ? answer with { Item = own } : null;
    }

    /// <summary>The UUID of the item the upgrade gives a variable, or null for a home item without one.</summary>
    private static string? SplitFrom(string home, RequestSubject field) =>
        Guid.TryParseExact(home, "N", out var id) ? SplitVariable.IdOf(id, field.Name).ToString("N") : null;

    private static IReadOnlyList<RequestSubject> Others(IReadOnlyList<FieldKind> fields, RememberedAnswer answer)
    {
        var held = fields.Where(each => SameItem(each.Item, answer.Item)).Select(each => each.Field).ToHashSet();
        return held.Remove(answer.Field) ? [.. held.Where(other => other.IsCustom)] : [];
    }

    /// <summary>The kinds this computer recorded for fields, where they aren't the ones the fields have now, a variable's also under the home item it was in.</summary>
    private static IEnumerable<FieldKind> Recorded(AgentRules rules, IReadOnlyList<FieldKind> fields, IReadOnlyList<string> homes) =>
        from held in fields
        from recorded in !held.Field.IsCustom || held.Field.IsAttachment ? [rules.RecordsFull ? FieldType.Secret : null]
            : homes.Where(home => IsSplit(held.Item) && SplitFrom(home, held.Field) is { } own && SameItem(own, held.Item)).Prepend(held.Item).Select(item => rules.ConfirmedFor(item, held.Field.Name))
        where recorded is not null && recorded != held.Kind.Type
        select held with { Kind = new RuledType(recorded.Value) };

    /// <summary>Whether a UUID is one made from a name, version 5, as a split variable's is.</summary>
    private static bool IsSplit(string item) => item is { Length: 32 } && item[12] == '5';

    /// <summary>
    /// Whether a field goes on being judged as a kind: one a Block names, or one recorded for it that a Block covers or that must be named,
    /// since the stricter of the two answers held until now.
    /// </summary>
    private static bool IsKept(IReadOnlyList<TypeRule> rules, FieldKind held, IReadOnlyList<FieldKind> fields) =>
        rules.Any(rule => rule.Rule == AccessRule.Block && (rule.Type == held.Kind || (rule.Type is null && !fields.Contains(held))))
        || (held.Kind.NamedOnly && !fields.Contains(held));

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

            // A project's rule is written for this vault's project alone, so one for every vault and one for this vault are one place there.
            var written = scope with { ThisVault = scope.ThisVault || scope.Project is not null };

            if (Said(kept, written) != answer || (answer == AccessRule.Block && deciding.SameScope(scope)))
            {
                kept.RemoveAll(held => held.SameScope(written));
                kept.Add(written with { Rule = answer });
            }
        }

        return kept;
    }

    /// <summary>What the sentences written so far answer throughout one scope, as <see cref="LinkedAccess"/> weighs them, or the defaults where none covers it.</summary>
    private static AccessRule Said(IReadOnlyList<TypeRule> kept, TypeRule scope)
    {
        var covering = kept.Where(held => Holds(held, scope)).ToList();
        return IsRefused(covering) || (scope.Type is { NamedOnly: true } && IsRefused([.. covering.Where(held => held.Type is not null || held.Rule == AccessRule.Block)])) ? AccessRule.Block : AccessRule.Ask;

        bool IsRefused(List<TypeRule> around)
        {
            var own = around.Where(held => held.Agent is not null).ToList();

            if (own.Count > 0)
            {
                around = [.. around.Where(held => held.Agent is not null || (held.Rule == AccessRule.Block && !own.Exists(mine => Holds(held, mine))))];
            }

            return around.Count == 0
                ? scope.Type is { NamedOnly: true }
                : around.Exists(held => held.Rule == AccessRule.Block && !around.Exists(other => other != held && Holds(held, other)));
        }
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

    private static bool SameItem(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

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
        && SameItem(block.Item, answer.Item)
        && answer.Field.IsUnderBlockOf(block.Field);

    /// <summary>Whether an Always allow won over some Block, which it never did for a kind that must be named.</summary>
    private static bool IsUnderABlock(IReadOnlyList<TypeRule> rules, string agent, RuledType kind) =>
        !kind.NamedOnly
        && rules.Any(rule => rule.Rule == AccessRule.Block && (rule.Type is null || rule.Type == kind) && (rule.Agent is null || string.Equals(rule.Agent, agent, StringComparison.Ordinal)));

    private static AccessSentence Says(string? agent, AccessActions actions, AccessPlace place, RuledType? kind, AccessRule answer) =>
        new(IdOf(agent, $"{actions}", place, kind?.Token), agent is null ? Who.AllAgents : Who.Agent(agent), actions, place, kind, answer);

    private static SightSentence Sees(string agent, AccessPlace place, Sight sight) => new(IdOf(agent, "see", place, null), Who.Agent(agent), place, sight);

    private static string IdOf(string? agent, string about, AccessPlace place, string? kind) =>
        System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', agent, about, place.Vault, place.Names?.Project, place.Names?.Stage, place.Item, place.Field?.Key, place.Pattern, kind))))[..16];
}
