namespace Keypaste.Core.Agents;

/// <summary>What one agent, or every agent, can read of a project.</summary>
/// <param name="Agent">The agent's name, or null for all agents.</param>
/// <param name="Answers">Its answer in each environment, in the order asked for.</param>
public sealed record AgentReading(string? Agent, IReadOnlyList<AgentAnswer> Answers)
{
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
            new AgentReading(null, all),
            .. from who in access.Askers
               where who != Who.AllAgents
               let own = environments.Select((environment, at) => Read(who, environment) is var answer && answer == all[at] ? AgentAnswer.Same : answer).ToList()
               where own.Exists(answer => answer != AgentAnswer.Same)
               select new AgentReading(who.Name, own),
        ];

        AgentAnswer Read(Who who, string environment)
        {
            var decision = access.RequestForNewItem(who, AccessActions.Read, RequestSubject.OfField("KEY"), new RuledType(FieldType.Secret), access.PlaceNamed(project, environment).Tags, access.FoldersNamed(EnvConvention.GroupPath(project))).Decide(now);
            return decision.Answer switch
            {
                AccessRule.Allow => AgentAnswer.Allowed,
                AccessRule.Block => AgentAnswer.Blocked,
                _ => access.Sentence(decision.By) is AccessSentence { IsDefault: false } said && AccessRows.AsksEachTime(said) ? AgentAnswer.AsksEachTime : AgentAnswer.AsksOnce,
            };
        }
    }
}
