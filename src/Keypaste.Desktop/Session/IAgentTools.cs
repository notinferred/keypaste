namespace Keypaste.Desktop.Session;

/// <summary>The AI tools keypaste can be added to.</summary>
internal interface IAgentTools
{
    /// <summary>The tools keypaste adds itself to, in the order they are offered.</summary>
    IReadOnlyList<AgentTool> Tools { get; }

    /// <summary>Works out what adding keypaste to a tool would change, and changes nothing.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>What it would change, or why it can't be added.</returns>
    Task<(ToolPlan? Plan, string? Problem)> PlanAsync(AgentTool tool);

    /// <summary>Works out what taking keypaste out of a tool and adding it again would change, and changes nothing.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>What it would change, or why it can't be added.</returns>
    Task<(ToolPlan? Plan, string? Problem)> PlanRepairAsync(AgentTool tool);

    /// <summary>What a person adds by hand to a tool that keypaste doesn't know.</summary>
    /// <param name="name">The agent's name.</param>
    /// <returns>The lines, or why there are none.</returns>
    (ToolPlan? Plan, string? Problem) PlanByHand(string name);

    /// <summary>Looks for the question a tool asks by itself before it uses keypaste.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>Whether it is stopped and what changes that, or null where it can't be stopped.</returns>
    Task<ToolQuestion?> QuestionAsync(AgentTool tool);

    /// <summary>Works out what taking keypaste out of a tool would change, and changes nothing.</summary>
    /// <param name="tool">The tool.</param>
    /// <returns>What it would change, null where the tool holds no keypaste, or why it can't be taken out.</returns>
    Task<(ToolRemoval? Removal, string? Problem)> PlanRemovalAsync(AgentTool tool);
}

/// <summary>An AI tool.</summary>
/// <param name="Id">Its ID in the catalog, which it is registered as and its agent's settings are kept under.</param>
/// <param name="Name">Its name, as it is shown.</param>
/// <param name="LoadCommand">What the person types in it so it loads keypaste, or null where it has to be started again.</param>
internal sealed record AgentTool(string Id, string Name, string? LoadCommand);
