namespace Keypaste.Desktop.Session;

/// <summary>Where a connected agent is in getting to keypaste.</summary>
internal enum AgentPresence
{
    /// <summary>It is running with keypaste.</summary>
    InSession = 0,

    /// <summary>It asked keypaste before, and isn't running with it now.</summary>
    Seen = 1,

    /// <summary>It is connected and nothing was heard from it lately.</summary>
    NotLoaded = 2,
}
