using Keypaste.Core.Agents;

namespace Keypaste.Desktop.ViewModels.Agents;

/// <summary>An answer keypaste remembers for this agent, as its row says it, with what Remove forgets.</summary>
/// <param name="Text">What the row says, every name in it scrubbed.</param>
/// <param name="Forget">The rules without it, or null for an answer held in memory until the vault locks.</param>
/// <param name="UntilLocked">The answer held in memory until the vault locks, which Remove ends without changing a rule; null for a kept one.</param>
internal sealed record RememberedRow(string Text, Func<AgentRules, AgentRules>? Forget, Keypaste.Core.Approval.UntilLockedAnswer? UntilLocked = null);
