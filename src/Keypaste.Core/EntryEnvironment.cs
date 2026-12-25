using Keypaste.Core.Agents;
using Keypaste.Core.Home;

namespace Keypaste.Core;

/// <summary>
/// One project environment an entry's own tags put it in, as the item's preview lists it, and whether an
/// agent gets its variables only once a person answers. Names only, never a value.
/// </summary>
/// <param name="Project">The project.</param>
/// <param name="Environment">The environment.</param>
/// <param name="ApprovalRequired">
/// Whether an agent's request for the entry's project variables is asked or blocked rather than allowed, by this
/// computer's rules or because one of the entry's own tags names a protected environment, which is asked every time.
/// Null when the vault's rules file in <see cref="KeypasteHome.AgentsDirectory"/> could not be read, which refuses every agent request until it reads again.
/// </param>
/// <remarks>Each of the entry's variables is decided by its type and the rules for Every agent in that project; live approval goes by the entry's tags.</remarks>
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
    /// <param name="rules">This computer's rules, from <see cref="KeypasteHome.AgentsPath"/>.</param>
    /// <param name="clock">What expiry is judged against.</param>
    /// <returns>Each environment once, empty for an entry in no project, or null when no entry answers to the name.</returns>
    /// <exception cref="VaultException">More than one entry answers to that name.</exception>
    public static IReadOnlyList<EntryEnvironment>? Read(Vault vault, EntryName entry, IAgentRules rules, TimeProvider clock)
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

        var read = rules.TryRead(out var held, out _) ? held : null;
        var item = vault.EntryUuid(entry);
        var kind = vault.Find(entry)?.Kind ?? ItemKind.None;
        var fields = (vault.Fields(entry) ?? []).Where(field => EnvConvention.IsEnvNamedField(field.Name)).ToList();
        var live = EnvProfileNames.RequiresLiveApproval(tags);

        bool? Required(string project) => read is null
            ? null
            : live || fields.Any(field => Decided(read, field, project).Rule != AccessRule.Allow);

        DecidedRule Decided(AgentRules held, EntryField field, string project)
        {
            var type = FieldTypes.OfCustom(field.Name, kind, field.Type, field.IsProtected);
            type = vault.FilledType(entry, field.Name) is { } filled ? FieldTypes.Stricter(type, filled) : type;

            return vault.ShowsAsNotSecret(entry, field.Name)
                ? AgentRules.DecideMarked(vault.MarkWaits(held, entry, field.Name), type, Decide)
                : Decide(type);

            DecidedRule Decide(FieldType decidedAs) => held.DecideHeld(null, item, field.Name, decidedAs, [project]);
        }

        var snapshot = vault.ReadEnvSnapshot();
        var now = clock.GetUtcNow();

        return [.. places.Select(place => new EntryEnvironment(place.Project, place.Environment, Required(place.Project))
        {
            Problems = OwnProblems(snapshot, entry, place.Project, place.Environment, now),
        })];
    }

    /// <summary>The problems resolving one environment finds in the variables <paramref name="entry"/> itself holds there.</summary>
    private static List<EnvProblem> OwnProblems(EnvSnapshot snapshot, EntryName entry, string project, string environment, DateTimeOffset now)
    {
        var resolved = EnvResolution.Resolve(snapshot, project, environment, keys: null, now, out var members);
        var ownKeys = members.Where(member => member.Entry.Name == entry).Select(member => member.Key).ToHashSet(StringComparer.Ordinal);

        return [.. resolved.ProblemsOf(ownKeys)];
    }
}
