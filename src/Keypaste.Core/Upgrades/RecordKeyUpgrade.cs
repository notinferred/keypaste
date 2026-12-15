namespace Keypaste.Core.Upgrades;

/// <summary>The custom-data keys keypaste 1.0.0 kept its records under, which the vault upgrade renames; nothing else reads them.</summary>
internal static class RecordKeyUpgrade
{
    /// <summary>Where keypaste 1.0.0 marked an item an agent's approved save created.</summary>
    internal const string FormerAgentCreated = "acaf.agent-created";
}
