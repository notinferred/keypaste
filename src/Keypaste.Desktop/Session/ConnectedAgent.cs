using Keypaste.Core.Agents;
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

    /// <summary>Who made the program that asks under its name, or null while no request says.</summary>
    internal AgentMaker? Maker { get; init; }

    /// <summary>Which program its settings are for, or null while nothing answers agents.</summary>
    internal AgentStanding? Standing { get; init; }

    /// <summary>What it is called on a screen: its tool's name, or its own.</summary>
    internal string Title => Tool is { } tool && McpClientCatalog.Find(tool) is { } client ? client.DisplayName : Name;

    /// <summary>What is known of an agent the vault has connected, from its sessions and its log lines.</summary>
    /// <param name="card">The agent's card.</param>
    /// <returns>The agent, or null for one that gives no name its settings could be kept under.</returns>
    /// <remarks>One nothing is known of is listed too: it has what is set for it whether or not its tool is found here.</remarks>
    internal static ConnectedAgent? From(McpClientCard card)
    {
        ArgumentNullException.ThrowIfNull(card);

        var presence = card switch
        {
            { Connections: > 0 } => AgentPresence.InSession,
            { LastSeen: not null } => AgentPresence.Seen,
            _ => AgentPresence.NotLoaded,
        };

        // The folder is of the session whose maker is told, so what is said together is of one program.
        var told = card.Sessions.FirstOrDefault(session => session.Maker == card.Maker);

        return (card.Label ?? card.Tool?.Id) is { } name
            ? new ConnectedAgent(name, card.Tool?.Id ?? McpClientCatalog.Find(name)?.Id, presence) { Folder = told?.Folder, Maker = card.Maker }
            : null;
    }
}
