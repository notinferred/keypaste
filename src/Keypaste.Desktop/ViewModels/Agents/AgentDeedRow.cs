using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>A line of what an agent did today.</summary>
/// <param name="Words">What it did.</param>
/// <param name="When">When, short.</param>
internal sealed record AgentDeedRow(IReadOnlyList<Word> Words, string When);
