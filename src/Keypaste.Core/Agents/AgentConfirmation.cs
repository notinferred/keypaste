namespace Keypaste.Core.Agents;

/// <summary>What the person said when asked whether an agent is their tool.</summary>
public enum AgentConfirmation
{
    /// <summary>Nothing yet, so its next request asks them.</summary>
    NotAsked = 0,

    /// <summary>It is.</summary>
    Yes = 1,

    /// <summary>It isn't, so what it was allowed has ended, and it isn't asked about again.</summary>
    No = 2,
}
