namespace Keypaste.Desktop.Session;

/// <summary>An agent that is connected to keypaste.</summary>
/// <param name="Name">Its name, which its settings are kept under.</param>
/// <param name="Tool">Its tool's ID in the catalog, or null for one set up by hand.</param>
/// <param name="Presence">Where it is.</param>
internal sealed record ConnectedAgent(string Name, string? Tool, AgentPresence Presence)
{
    /// <summary>The folder it says it runs in, short, or null while it doesn't run.</summary>
    internal string? Folder { get; init; }
}
