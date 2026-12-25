namespace Keypaste.Desktop.Session;

/// <summary>What one agent, or every agent, can read of a project.</summary>
/// <param name="Agent">The agent's name, or null for all agents.</param>
/// <param name="Answers">Its answer in each environment, in the order asked for.</param>
internal sealed record AgentReading(string? Agent, IReadOnlyList<AgentAnswer> Answers);
