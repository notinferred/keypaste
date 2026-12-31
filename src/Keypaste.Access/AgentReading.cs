namespace Keypaste.Access;

/// <summary>What one agent, or every agent, can read of a project.</summary>
/// <param name="Agent">The agent's name, or null for all agents.</param>
/// <param name="Answers">Its answer in each environment, in the order asked for.</param>
public sealed record AgentReading(string? Agent, IReadOnlyList<AgentAnswer> Answers)
{
    /// <summary>Whether each answer comes from a rule about that environment alone, which ends with it, rather than one that reaches further.</summary>
    public IReadOnlyList<bool> AreItsOwn { get; init; } = [];

    /// <summary>All agents first, then each agent whose answer differs in some environment, by what decides a key nothing is said of by itself.</summary>
    /// <param name="access">What is set for agents in the vault.</param>
    /// <param name="project">The project.</param>
    /// <param name="environments">Its environments, in the order they show.</param>
    /// <param name="now">The time.</param>
    /// <returns>What each reads.</returns>
    public static IReadOnlyList<AgentReading> Of(LinkedAccess access, string project, IReadOnlyList<string> environments, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(access);
        ArgumentNullException.ThrowIfNull(environments);
        var all = environments.Select(environment => Read(Who.AllAgents, environment)).ToList();
        return
        [
            new AgentReading(null, [.. all.Select(read => read.Answer)]) { AreItsOwn = [.. all.Select(read => read.IsItsOwn)] },
            .. from who in access.Askers
               where who != Who.AllAgents
               let own = environments.Select((environment, at) => Read(who, environment) is var read && read.Answer == all[at].Answer ? read with { Answer = AgentAnswer.Same } : read).ToList()
               where own.Exists(read => read.Answer != AgentAnswer.Same)
               select new AgentReading(who.Name, [.. own.Select(read => read.Answer)]) { AreItsOwn = [.. own.Select(read => read.IsItsOwn)] },
        ];

        (AgentAnswer Answer, bool IsItsOwn) Read(Who who, string environment)
        {
            var decision = access.RequestForNewItem(who, AccessActions.Read, RequestSubject.OfField("KEY"), new RuledType(FieldType.Secret), access.PlaceNamed(project, environment).Tags, access.FoldersNamed(EnvConvention.GroupPath(project))).Decide(now);
            var by = access.Sentence(decision.By);
            var answer = decision.Answer switch
            {
                AccessRule.Allow => AgentAnswer.Allowed,
                AccessRule.Block => AgentAnswer.Blocked,
                _ => by is AccessSentence { IsDefault: false } said && AsksEachTime(said) ? AgentAnswer.AsksEachTime : AgentAnswer.AsksOnce,
            };
            return (answer, by?.Place.Stage is not null);
        }
    }

    // An Ask for the whole vault or for all projects asks each time, and one for what is seen once per project.
    private static bool AsksEachTime(AccessSentence sentence) =>
        sentence.Place.Stages == StageKind.Any || (sentence is { Kind: null, Place: { InSight: false, IsPartOfAVault: false } });
}
