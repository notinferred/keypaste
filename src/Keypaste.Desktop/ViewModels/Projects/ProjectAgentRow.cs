namespace Keypaste.Desktop.ViewModels.Projects;

/// <summary>What one agent, or every agent, can read of a project.</summary>
/// <param name="Name">The agent's name, or "All agents".</param>
/// <param name="Icon">Its icon.</param>
/// <param name="Columns">Its answer in each environment.</param>
internal sealed record ProjectAgentRow(string Name, string Icon, IReadOnlyList<ProjectAgentColumn> Columns);
