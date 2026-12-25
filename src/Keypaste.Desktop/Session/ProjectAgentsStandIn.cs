namespace Keypaste.Desktop.Session;

/// <summary>Says every agent asks once, and what it was given for agents that differ. It stands where the rules for agents will be read.</summary>
internal sealed class ProjectAgentsStandIn : IProjectAgents
{
    /// <summary>Agents that differ, by name, with the environments they get nothing from.</summary>
    internal Dictionary<string, IReadOnlyList<string>> Blocked { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<AgentReading> Read(string project, IReadOnlyList<string> environments) =>
    [
        new AgentReading(null, [.. environments.Select(_ => AgentAnswer.AsksOnce)]),
        .. Blocked.Select(agent => new AgentReading(agent.Key, [.. environments.Select(environment => agent.Value.Contains(environment, StringComparer.Ordinal) ? AgentAnswer.Blocked : AgentAnswer.Same)])),
    ];
}
