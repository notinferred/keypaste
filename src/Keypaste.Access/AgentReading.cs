namespace Keypaste.Access;

/// <summary>What happens when one agent, or any of them, uses a project's keys, including those outside its scope.</summary>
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
        var all = new AgentAccessTree(access, Who.AllAgents, VaultContents.None, now).UsesIn(places).ToList();
        var agents = access.Sentences.Access.Concat<AccessStatement>(access.Sentences.Seen)
            .Select(sentence => sentence.Who).Where(who => who.Kind == AskerKind.Agent).Distinct().OrderBy(who => who.Name, StringComparer.Ordinal);
        return
        [
            new AgentReading(null, [.. all.Select(read => Worded(read.Answers))]) { AreItsOwn = [.. all.Select(read => read.IsItsOwn)] },
            .. from who in agents
               let own = new AgentAccessTree(access, who, VaultContents.None, now).UsesIn(places)
                   .Select((read, at) => (Answer: read.Answers.SequenceEqual(all[at].Answers) ? AgentAnswer.Same : Worded(read.Answers), read.IsItsOwn)).ToList()
               where own.Exists(read => read.Answer != AgentAnswer.Same)
               select new AgentReading(who.Name, [.. own.Select(read => read.Answer)]) { AreItsOwn = [.. own.Select(read => read.IsItsOwn)] },
        ];
    }

    private static AgentAnswer Worded(IReadOnlyList<AccessRule> answers) => answers.Distinct().ToList() switch
    {
        [AccessRule.Allow] => AgentAnswer.Allowed,
        [AccessRule.Block] => AgentAnswer.Blocked,
        [_] => AgentAnswer.Asks,
        _ => answers.Contains(AccessRule.Block) ? AgentAnswer.SomeNever : AgentAnswer.SomeAsk,
    };
}
