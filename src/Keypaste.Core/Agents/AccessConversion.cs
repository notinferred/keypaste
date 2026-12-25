using Keypaste.Core.Upgrades;

namespace Keypaste.Core.Agents;

/// <summary>What the rules keypaste 1.0.2 sealed leave behind once access is written as sentences: what the person blocked or hid. Everything else asks, or starts as a new person's does.</summary>
/// <remarks>
/// No never covers less than the Block it comes from, and three cover more: a card's or an identity's covers its fields shown in the clear
/// too, one on custom fields covers a card's and an identity's, and one on notes, attachments or one-time codes covers every value of that type.
/// A choice the file holds is kept even where it repeats a default. Every agent's run is written only while it is on, and keypaste 1.0.0
/// wrote an agent's own run the same whether it was off or following, so an off in either can't be told from never turned on and leaves nothing.
/// </remarks>
internal static class AccessConversion
{
    // What a rule decided: the value in the conversation and in a command, and a web request is one more way to use it.
    private const AccessActions _ruled = AccessActions.Read | AccessActions.Use;

    /// <summary>The sentences for one vault's rules, over the defaults: a never for each Block, and an ask wherever another rule won over one.</summary>
    /// <param name="rules">The rules, as the file sealed for this vault says them.</param>
    /// <param name="known">The vault, whose ID the sentences name it by.</param>
    /// <param name="items">The vault's live items.</param>
    /// <returns>The sentences; the same rules always give the same IDs.</returns>
    internal static AccessSentences Convert(EarlierRules rules, KnownVault known, IReadOnlyList<MappedItem> items)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(items);

        var answers = Answers(rules.Answers, items);

        return AccessSentences.Defaults with
        {
            Vaults = [known],
            Access =
            [
                .. AccessSentences.Defaults.Access,
                .. rules.Rules
                    .Where(rule => rule.Rule == AccessRule.Block || (rule.Agent is not null && IsBlocked(null, rule.Category)))
                    .SelectMany(rule => Groups(rule.Category).Select(group => Says(rule.Agent, Ruled(rule.Agent, rule.Rule, group.Actions), new AccessPlace { Vault = known.Id, Fields = group.Fields }, group.Kind, rule.Rule))),
                .. answers
                    .Where(answer => answer.Rule == AccessRule.Block)
                    .Select(answer => Says(answer.Agent, _ruled, In(answer), null, AccessRule.Block) with { OtherFields = Others(items, answer) }),
                .. answers
                    .Where(answer => answer.Rule == AccessRule.Allow && !answers.Exists(block => IsBlockOver(block, answer))
                        && Categories(answer.Field).Any(category => IsBlocked(answer.Agent, category) || IsBlocked(null, category)))
                    .Select(answer => Says(answer.Agent, Ruled(answer.Agent, answer.Rule, _ruled), In(answer), null, answer.Rule)),
                .. rules.Agents
                    .Where(agent => agent.Run == false)
                    .Select(agent => Says(agent.Name, AccessActions.Commands, AccessPlace.Everywhere, null, AccessRule.Block)),
            ],
        };

        AccessPlace In(RememberedAnswer answer) => new() { Vault = known.Id, Item = answer.Item, Field = answer.Field };

        bool IsBlocked(string? agent, EarlierCategory category) =>
            rules.Rules.Any(rule => rule.Rule == AccessRule.Block && rule.Category == category && string.Equals(rule.Agent, agent, StringComparison.Ordinal));

        // An agent that may run nothing runs nothing where a rule asks either, which would be more exact than that.
        AccessActions Ruled(string? agent, AccessRule rule, AccessActions actions) =>
            rule != AccessRule.Block && rules.Agents.Any(held => held.Run == false && string.Equals(held.Name, agent, StringComparison.Ordinal)) ? actions & ~AccessActions.Commands : actions;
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

    /// <summary>The ID a vault is known by when its rules are carried over: the same for each reading of them until they are written.</summary>
    internal static string VaultId(string home, string key, string root) => System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{home}\n{key}\n{root}")))[..16];

    private static AccessPlace In(string pattern, string vault) => EntryExposure.TryReadProject(pattern, out var project, out var stage, out var rest)
        ? new() { Vault = vault, Names = new ProjectNames(project, stage), Pattern = rest }
        : new() { Vault = vault, Pattern = pattern };

    /// <summary>What a category is as sentences. A one-time code's setup key goes with the codes made from it, though reading it is refused by default already.</summary>
    private static IReadOnlyList<(FieldGroup? Fields, RuledType? Kind, AccessActions Actions)> Groups(EarlierCategory category) => category switch
    {
        EarlierCategory.Password => [(FieldGroup.Passwords, null, _ruled)],
        EarlierCategory.Custom => [(FieldGroup.CustomFields, null, _ruled)],
        EarlierCategory.Variable => [(FieldGroup.ProjectKeys, null, _ruled)],
        EarlierCategory.Card => [(FieldGroup.CardFields, null, _ruled)],
        EarlierCategory.Identity => [(FieldGroup.IdentityFields, null, _ruled)],
        EarlierCategory.OneTimeCode => [(null, new RuledType(FieldType.OneTimeCode), _ruled), (null, new RuledType(FieldType.OneTimeCode, SetupKey: true), AccessActions.Use)],
        EarlierCategory.Notes => [(null, new RuledType(FieldType.Note), _ruled)],
        _ => [(null, new RuledType(FieldType.File), _ruled)],
    };

    /// <summary>The categories a field could have been in; which one a custom field was in went by its item.</summary>
    private static IReadOnlyList<EarlierCategory> Categories(RequestSubject field) => field switch
    {
        { IsAttachment: true } => [EarlierCategory.Attachment],
        { Name: "password" } => [EarlierCategory.Password],
        { Name: "notes" } => [EarlierCategory.Notes],
        { Name: CredentialFields.Totp } => [EarlierCategory.OneTimeCode],
        _ => [EarlierCategory.Custom, EarlierCategory.Variable, EarlierCategory.Card, EarlierCategory.Identity],
    };

    /// <summary>
    /// The answers remembered for fields, one for a variable the upgrade gave its own item following it there. Where neither has
    /// the field, as while it is in Trash, the variable may come back as either, so both keep the answer.
    /// </summary>
    private static List<RememberedAnswer> Answers(IReadOnlyList<RememberedAnswer> remembered, IReadOnlyList<MappedItem> items)
    {
        return [.. remembered.SelectMany(answer => OwnItem(answer) is not { } own ? [answer] : Holds(answer) || !Holds(own) ? [answer, own] : new[] { own }).Distinct()];

        bool Holds(RememberedAnswer answer) => items.Any(held => SameItem(held.Id, answer.Item) && (!answer.Field.IsCustom || held.Subjects.Contains(answer.Field)));

        RememberedAnswer? OwnItem(RememberedAnswer answer) =>
            !answer.Field.IsAttachment && SplitFrom(answer.Item, answer.Field) is { } own && (items.Any(held => SameItem(held.Id, own)) || !Holds(answer)) ? answer with { Item = own } : null;
    }

    /// <summary>The UUID of the item the upgrade gives a variable, or null for a home item without one.</summary>
    private static string? SplitFrom(string home, RequestSubject field) =>
        Guid.TryParseExact(home, "N", out var id) ? SplitVariable.IdOf(id, field.Name).ToString("N") : null;

    private static IReadOnlyList<RequestSubject> Others(IReadOnlyList<MappedItem> items, RememberedAnswer answer)
    {
        var held = items.Where(each => SameItem(each.Id, answer.Item)).SelectMany(each => each.Subjects).ToHashSet();
        return held.Remove(answer.Field) ? [.. held.Where(other => other.IsCustom)] : [];
    }

    private static bool SameItem(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private static bool IsBlockOver(RememberedAnswer block, RememberedAnswer answer) =>
        block.Rule == AccessRule.Block
        && string.Equals(block.Agent, answer.Agent, StringComparison.Ordinal)
        && SameItem(block.Item, answer.Item)
        && answer.Field.IsUnderBlockOf(block.Field);

    /// <summary>A sentence that refuses where the rule did and asks where it did anything else.</summary>
    private static AccessSentence Says(string? agent, AccessActions actions, AccessPlace place, RuledType? kind, AccessRule rule) =>
        new(IdOf(agent, $"{actions}", place, kind?.Token), agent is null ? Who.AllAgents : Who.Agent(agent), actions, place, kind, rule == AccessRule.Block ? AccessRule.Block : AccessRule.Ask);

    private static SightSentence Sees(string agent, AccessPlace place, Sight sight) => new(IdOf(agent, "see", place, null), Who.Agent(agent), place, sight);

    private static string IdOf(string? agent, string about, AccessPlace place, string? kind) =>
        System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', agent, about, place.Vault, place.Names?.Project, place.Names?.Stage, place.Item, place.Field?.Key, place.Fields, place.Pattern, kind))))[..16];
}
