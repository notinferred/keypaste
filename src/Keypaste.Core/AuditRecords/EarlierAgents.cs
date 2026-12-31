using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Core.Clients;

namespace Keypaste.Core.AuditRecords;

/// <summary>The agents that used a vault through a keypaste from before each vault listed its own, by the lines such a keypaste wrote.</summary>
/// <remarks>Lines written since name who acted, so an agent refused in a vault it isn't connected in is never taken for one that used it.</remarks>
internal static class EarlierAgents
{
    /// <summary>Finds them.</summary>
    /// <param name="lines">The log.</param>
    /// <param name="vaultKey">The vault's identity key.</param>
    /// <param name="vaultId">The ID kept for this vault in the agent rules, or null while there is none.</param>
    /// <returns>Each agent once, with the patterns its latest such line holds.</returns>
    internal static IReadOnlyList<EarlierAgent> In(IReadOnlyList<AuditEntry> lines, string vaultKey, string? vaultId = null) =>
    [
        .. lines
            .Where(line => line is { NamesActor: false, Granted: true, Actor: AuditActor.Agent, Exposure.Count: > 0 }
                && McpClientCards.IsFromABridge(line) && AgentNames.IsNamed(line.Label) && line.BelongsTo(vaultKey, vaultId))
            .GroupBy(line => line.Label, StringComparer.Ordinal)
            .Select(agent => new EarlierAgent(agent.Key, agent.Last().Exposure))
            .Where(agent => EntryExposure.TryCreate(agent.Patterns, out _, out _)),
    ];
}
