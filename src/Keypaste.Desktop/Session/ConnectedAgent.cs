using Keypaste.Core.Clients;

namespace Keypaste.Desktop.Session;

/// <summary>An agent that is connected to keypaste.</summary>
/// <param name="Name">The name its bridge gives, which its settings are kept under and its requests are matched by.</param>
/// <param name="Tool">Its tool's ID in the catalog, or null for one set up by hand.</param>
/// <param name="Presence">Where it is.</param>
internal sealed record ConnectedAgent(string Name, string? Tool, AgentPresence Presence)
{
    /// <summary>The folder it says it runs in, short, or null while it doesn't run.</summary>
    internal string? Folder { get; init; }

    /// <summary>What it is called on a screen: its tool's name, or its own.</summary>
    internal string Title => Tool is { } tool && McpClientCatalog.Find(tool) is { } client ? client.DisplayName : Name;

    /// <summary>What is known of an agent, from its sessions, its log lines and its tool's own configuration.</summary>
    /// <param name="card">The agent's card.</param>
    /// <returns>The agent, or null for one that isn't connected or gives no name its settings could be kept under.</returns>
    internal static ConnectedAgent? From(McpClientCard card)
    {
        ArgumentNullException.ThrowIfNull(card);

        AgentPresence? presence = card switch
        {
            { Connections: > 0 } => AgentPresence.InSession,
            { LastSeen: not null } => AgentPresence.Seen,
            { Presence.State: McpToolState.Connected } => AgentPresence.NotLoaded,
            _ => null,
        };

        return presence is { } at && (card.Label ?? card.Tool?.Id) is { } name
            ? new ConnectedAgent(name, card.Tool?.Id ?? McpClientCatalog.Find(name)?.Id, at) { Folder = card.Sessions.Count > 0 ? card.Sessions[0].Folder : null }
            : null;
    }
}
