namespace Keypaste.Access;

/// <summary>What happens when one agent, or any of them, uses a project's keys, as the environment's row on its page says.</summary>
/// <param name="Agent">The agent's name, or null for all agents.</param>
/// <param name="Answers">Its answer in each environment, in the order asked for.</param>
public sealed record AgentReading(string? Agent, IReadOnlyList<AgentAnswer> Answers)
{
    /// <summary>Whether each answer comes from a rule about that environment alone, which ends with it, rather than one that reaches further.</summary>
    public IReadOnlyList<bool> AreItsOwn { get; init; } = [];

    /// <summary>All agents first, then each agent whose answer differs in some environment.</summary>
    /// <param name="access">What is set for agents in the vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="environments">Its environments, in the order they show.</param>
    /// <param name="now">The time.</param>
    /// <returns>What each gets.</returns>
    public static IReadOnlyList<AgentReading> Of(LinkedAccess access, string project, IReadOnlyList<string> environments, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(environments);
        var places = environments.Select(environment => access.PlaceNamed(project, environment)).ToList();
        var all = Read(Who.AllAgents);
        return
        [
            new AgentReading(null, [.. all.Select(read => read.Answer)]) { AreItsOwn = [.. all.Select(read => read.IsItsOwn)] },
            .. from who in access.Askers
               where who != Who.AllAgents
               let own = Read(who).Select((read, at) => read.Answer == all[at].Answer ? read with { Answer = AgentAnswer.Same } : read).ToList()
               where own.Exists(read => read.Answer != AgentAnswer.Same)
               select new AgentReading(who.Name, [.. own.Select(read => read.Answer)]) { AreItsOwn = [.. own.Select(read => read.IsItsOwn)] },
        ];

        List<(AgentAnswer Answer, bool IsItsOwn)> Read(Who who)
        {
            AgentAccessTree page = new(access, who, VaultContents.None, now);
            return [.. places.Select(place => place.EnvironmentId.Length == 0 || access.Vault is null ? OfNew(who, place)
                : page.At(new AccessPlace { Vault = access.Vault, Project = place.ProjectId, Stage = place.EnvironmentId, Names = new ProjectNames(place.Project, place.Environment) }) is var row ? (Worded(row.Answers), row.Said is not null) : default)];
        }

        // An environment without an ID yet has no row, nor has any until the person says which vault this is, and nothing can be said of it alone.
        (AgentAnswer Answer, bool IsItsOwn) OfNew(Who who, AskedPlace place) =>
            (Worded([access.RequestForNewItem(who, AccessActions.Commands, RequestSubject.OfField("KEY"), new RuledType(FieldType.Secret), place.Tags, access.FoldersNamed(EnvConvention.GroupPath(project))).Decide(now).Answer]), false);
    }

    private static AgentAnswer Worded(IReadOnlyList<AccessRule> answers) => answers switch
    {
        [AccessRule.Allow] => AgentAnswer.Allowed,
        [AccessRule.Block] => AgentAnswer.Blocked,
        [_] => AgentAnswer.Asks,
        _ => answers.Contains(AccessRule.Block) ? AgentAnswer.SomeNever : AgentAnswer.SomeAsk,
    };
}
