namespace Keypaste.Core.Agents;

/// <summary>What today's settings leave behind once access is written as sentences: what the person blocked or hid. Everything else starts as a new person's does.</summary>
/// <remarks>
/// A choice the file holds is kept even where it repeats a default. Every agent's run is written only while it is on, and keypaste 1.0.0
/// wrote an agent's own run the same whether it was off or following, so an off in either can't be told from never turned on and leaves nothing.
/// </remarks>
public static class AccessConversion
{
    /// <summary>The sentences for one vault's rules: a never for each Block, over the defaults.</summary>
    /// <param name="rules">The rules, as this vault reads them.</param>
    /// <param name="vault">The vault's key, which its own rules are written for.</param>
    /// <returns>The sentences; the same rules always give the same IDs.</returns>
    public static AccessSentences Convert(AgentRules rules, string vault)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentException.ThrowIfNullOrEmpty(vault);

        // A Block refused the value in the conversation and in a command, and a web request is one more way to use it.
        const AccessActions Blocked = AccessActions.Read | AccessActions.Use;

        return AccessSentences.Defaults with
        {
            Access =
            [
                .. AccessSentences.Defaults.Access,
                .. rules.Rules
                    .Where(rule => rule.Rule == AccessRule.Block)
                    .Select(rule => Never(rule.Agent, Blocked, new AccessPlace { Vault = rule.ThisVault ? vault : null, Project = rule.Project }, rule.Type)),
                .. rules.Answers
                    .Where(answer => answer.Rule == AccessRule.Block)
                    .Select(answer => Never(answer.Agent, Blocked, new AccessPlace { Item = answer.Item, Field = answer.Field }, null)),
                .. rules.Agents
                    .Where(agent => agent.Run == false)
                    .Select(agent => Never(agent.Name, AccessActions.Commands, AccessPlace.Everywhere, null)),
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

    private static AccessSentence Never(string? agent, AccessActions actions, AccessPlace place, RuledType? kind) =>
        new(IdOf(agent, $"{actions}", place, kind?.Token), agent, actions, place, kind, AccessRule.Block);

    private static SightSentence Sees(string agent, AccessPlace place, Sight sight) => new(IdOf(agent, "see", place, null), agent, place, sight);

    private static string IdOf(string? agent, string about, AccessPlace place, string? kind) =>
        System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', agent, about, place.Vault, place.Project, place.Stages, place.Item, place.Field?.Key, place.Pattern, kind))))[..16];
}
