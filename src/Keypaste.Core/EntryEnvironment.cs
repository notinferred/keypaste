using Keypaste.Core.Agents;

namespace Keypaste.Core;

/// <summary>
/// One project environment an entry's own tags put it in, as the item's preview lists it, and whether an
/// agent gets its variables only once a person answers. Names only, never a value.
/// </summary>
/// <param name="Project">The project.</param>
/// <param name="Environment">The environment.</param>
/// <param name="ApprovalRequired">
/// Whether every agent has to ask for one of the entry's project variables there, or doesn't get it. Null when what is set for agents
/// could not be read, which refuses every agent request until it reads again.
/// </param>
public sealed record EntryEnvironment(string Project, string Environment, bool? ApprovalRequired)
{
    /// <summary>
    /// Each of the entry's own variables that resolving this environment refuses and why, in <see cref="EnvResolution"/>'s
    /// words, as the environment's own screen judges it; empty when every one would be released.
    /// </summary>
    public IReadOnlyList<EnvProblem> Problems { get; init; } = [];

    /// <summary>The environments an entry's own project tags put it in, in the order of its tags.</summary>
    /// <param name="vault">The open vault.</param>
    /// <param name="entry">The entry.</param>
    /// <param name="access">What is set for agents, or null when it can't be read.</param>
    /// <param name="rules">What this computer recorded of the vault's types.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>Each environment once, empty for an entry in no project, or null when no entry answers to the name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public static IReadOnlyList<EntryEnvironment>? Read(Vault vault, EntryName entry, LinkedAccess? access, AgentRules rules, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(vault);
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(clock);

        if (vault.Tags(entry) is not { } tags)
        {
            return null;
        }

        var places = tags
            .Select(ProjectTag.Read)
            .Where(tag => tag.Kind == ProjectTagKind.Member)
            .Select(tag => (Project: tag.Project!, Environment: tag.Environment!))
            .Distinct()
            .ToList();

        if (places.Count == 0)
        {
            return [];
        }

        var item = vault.EntryUuid(entry);
        var kind = vault.Find(entry)?.Kind ?? ItemKind.None;
        var fields = (vault.Fields(entry) ?? []).Where(field => EnvConvention.IsEnvNamedField(field.Name)).ToList();
        var snapshot = vault.ReadEnvSnapshot([.. places.Select(place => place.Project).Distinct(StringComparer.Ordinal)]);
        var now = clock.GetUtcNow();

        return [.. places.Select(place => new EntryEnvironment(place.Project, place.Environment, Required(new KeyStage(place.Project, place.Environment)))
        {
            Problems = OwnProblems(snapshot, entry, place.Project, place.Environment, now),
        })];

        bool? Required(KeyStage stage) => access is null || item is null ? null : access.Askers.All(who => fields.Any(field => Answer(who, field, stage) != AccessRule.Allow));

        AccessRule? Answer(Who who, EntryField field, KeyStage stage)
        {
            var type = FieldTypes.OfCustom(field.Name, kind, field.Type, field.IsProtected);
            var ruled = new RuledType(vault.FilledType(entry, field.Name) is { } filled ? FieldTypes.Stricter(type, filled) : type);
            return access!.Request(who, AccessActions.Read, item!, RequestSubject.OfField(field.Name), ruled, stage, vault.ShowsAsNotSecret(entry, field.Name) && !vault.MarkWaits(rules, entry, field.Name))?.Decide(now).Answer;
        }
    }

    /// <summary>The problems resolving one environment finds in the variables <paramref name="entry"/> itself holds there.</summary>
    private static List<EnvProblem> OwnProblems(EnvSnapshot snapshot, EntryName entry, string project, string environment, DateTimeOffset now)
    {
        var resolved = EnvResolution.Resolve(snapshot, project, environment, keys: null, now, out var members);
        var ownKeys = members.Where(member => member.Entry.Name == entry).Select(member => member.Key).ToHashSet(StringComparer.Ordinal);

        return [.. resolved.ProblemsOf(ownKeys)];
    }
}
