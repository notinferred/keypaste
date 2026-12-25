namespace Keypaste.Desktop.Session;

/// <summary>The AI tools keypaste can be added to.</summary>
internal interface IAgentTools
{
    /// <summary>The tools keypaste adds itself to, in the order they are offered.</summary>
    IReadOnlyList<AgentTool> Tools { get; }

    /// <summary>Adds keypaste to a tool.</summary>
    /// <param name="tool">The tool.</param>
    /// <param name="cancelled">Set once nobody waits for it.</param>
    /// <returns>Null once it is added, or why it isn't, in words for the person.</returns>
    Task<string?> ConnectAsync(AgentTool tool, CancellationToken cancelled);

    /// <summary>What a person adds by hand to a tool that keypaste doesn't know.</summary>
    /// <param name="name">The agent's name.</param>
    /// <returns>The lines.</returns>
    string LinesFor(string name);

    /// <summary>Opens what checks and mends an agent's connection.</summary>
    void Repair(ConnectedAgent agent);

    /// <summary>Opens what takes keypaste out of an agent's tool, which asks first.</summary>
    void Disconnect(ConnectedAgent agent);
}

/// <summary>An AI tool.</summary>
/// <param name="Id">Its ID in the catalog.</param>
/// <param name="Name">Its name, which its agent's settings are kept under.</param>
/// <param name="LoadCommand">What the person types in it so it loads keypaste, or null where it has to be started again.</param>
internal sealed record AgentTool(string Id, string Name, string? LoadCommand);
