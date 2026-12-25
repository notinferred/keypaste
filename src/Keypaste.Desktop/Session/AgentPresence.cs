namespace Keypaste.Desktop.Session;

/// <summary>Where a connected agent is in getting to keypaste.</summary>
internal enum AgentPresence
{
    /// <summary>It is running with keypaste.</summary>
    InSession = 0,

    /// <summary>It asked keypaste before, and isn't running with it now.</summary>
    Seen = 1,

    /// <summary>Its tool holds keypaste and hasn't loaded it yet.</summary>
    NotLoaded = 2,
}
