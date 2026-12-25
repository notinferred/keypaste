namespace Keypaste.Desktop.Session;

/// <summary>What agents can read of a project, as its Agents page shows it.</summary>
internal interface IProjectAgents
{
    /// <summary>All agents first, then each agent whose answer differs in some environment.</summary>
    /// <param name="project">The project.</param>
    /// <param name="environments">Its environments, in the order they show.</param>
    IReadOnlyList<AgentReading> Read(string project, IReadOnlyList<string> environments);
}
