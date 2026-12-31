using Keypaste.Core.Agents;
using Keypaste.Core.Audit;
using Keypaste.Messages.Ipc;

namespace Keypaste.Core.Clients;

/// <summary>Whether a client is attached now.</summary>
public enum ClientStatus
{
    /// <summary>At least one of its bridges is attached to the live session.</summary>
    Connected = 0,

    /// <summary>Seen in this vault's audit lines or known to <c>agents.toml</c>, and not attached now.</summary>
    Idle = 1,
}

/// <summary>One agent or AI tool as the Agents screen shows it: never a value.</summary>
/// <param name="Key">Its label, or <c>name:</c> and the name it gave when it has no label; a found tool's is its id, and every other agent's <c>*</c>.</param>
/// <param name="Name">What a person reads.</param>
/// <param name="Label">Its <c>--client-label</c>, or null.</param>
/// <param name="Kind">How it reaches keypaste.</param>
/// <param name="Status">Whether it is attached now.</param>
/// <param name="Connections">How many of its bridges are attached now.</param>
/// <param name="LastSeen">When it last asked for anything, or null when never.</param>
public sealed record McpClientCard(
    string Key,
    string Name,
    string? Label,
    string Kind,
    ClientStatus Status,
    int Connections,
    DateTimeOffset? LastSeen)
{
    /// <summary>The catalogue's tool this card is, when its key is a tool's id.</summary>
    public McpClient? Tool { get; init; }

    /// <summary>Whether the tool was found on this computer and holds keypaste; null when it was not found, or the card is no tool's.</summary>
    public McpToolPresence? Presence { get; init; }

    /// <summary>What a found tool's own configuration starts for keypaste, or null when it holds none or it cannot be read.</summary>
    public McpEntryLaunch? Launch { get; init; }

    /// <summary>The file a found tool's configuration was read from, or null for a tool set up by its own command that names none.</summary>
    public string? Configuration { get; init; }

    /// <summary>Who made the program that asks: of its live sessions the least sure, else as its last recorded request found it; null when no request says.</summary>
    public AgentMaker? Maker { get; init; }

    /// <summary>Each live session: the folder it says it runs in, display only (T-3), and when it last asked.</summary>
    public IReadOnlyList<McpClientSession> Sessions { get; init; } = [];
}

/// <summary>One bridge of a client attached now.</summary>
/// <param name="Folder">The folder it says it runs in, or null; display only (T-3).</param>
/// <param name="LastRequestAt">When it last asked for anything, or attached when <paramref name="HasAsked"/> is false.</param>
/// <param name="HasAsked">Whether it has asked for anything; without, the AI tool only has keypaste loaded.</param>
public sealed record McpClientSession(string? Folder, DateTimeOffset LastRequestAt, bool HasAsked)
{
    /// <summary>Who made the program at its end.</summary>
    public AgentMaker Maker { get; init; } = AgentMaker.Unknown;
}

/// <summary>
/// The agents and AI tools of one vault: the agents attached now, those its audit lines name and those
/// <c>agents.toml</c> knows, the tools found on this computer, and every other agent
/// last. What an agent says about itself decides nothing (THREATS.md T-3).
/// </summary>
public static class McpClientCards
{
    /// <summary>How far back an audit line makes a client worth listing.</summary>
    public static readonly TimeSpan SeenWindow = TimeSpan.FromDays(30);

    /// <summary>How a client that reaches keypaste through a bridge is described.</summary>
    public const string StdioKind = "MCP stdio";

    /// <summary>What the card whose settings every agent without its own gets is called.</summary>
    public const string EveryOtherAgent = "Every other agent";

    private static readonly HashSet<string> _bridgeTools = new([AuditTools.List, AuditTools.Find, AuditTools.Credential, AuditTools.Set, AuditTools.Save, AuditTools.Value, AuditTools.ItemChange, AuditTools.Run], StringComparer.Ordinal);

    /// <summary>Whether a line is of something an agent asked through a bridge; a run from a terminal, the shell hook or a token names a client but has none.</summary>
    internal static bool IsFromABridge(AuditEntry line) => _bridgeTools.Contains(line.Tool);

    /// <summary>Builds the cards: each agent, each tool found on this computer, and every other agent.</summary>
    /// <param name="connected">The clients attached to the live session.</param>
    /// <param name="audit">Audit entries read so far.</param>
    /// <param name="vaultKey">The vault's identity key; lines of other vaults are ignored.</param>
    /// <param name="rules">This computer's rules, whose known agents are each listed.</param>
    /// <param name="findings">The tools <see cref="McpToolSurvey"/> found; a tool's card is keyed by its id, so an agent of that name shares it.</param>
    /// <param name="now">The time the window is measured from.</param>
    /// <param name="vaultId">The ID kept for this vault in the agent rules, or null while there is none.</param>
    /// <returns>
    /// Agents attached now, then the most recently seen, then found tools not yet used (connected first, in
    /// catalogue order), then agents <c>agents.toml</c> alone knows, by key, then every other agent.
    /// </returns>
    public static IReadOnlyList<McpClientCard> Build(
        IReadOnlyList<ConnectedClient> connected,
        IReadOnlyList<AuditEntry> audit,
        string vaultKey,
        AgentRules rules,
        IReadOnlyList<McpToolFinding> findings,
        DateTimeOffset now,
        string? vaultId = null)
    {
        ArgumentNullException.ThrowIfNull(connected);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(vaultKey);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(findings);

        var cards = new Dictionary<string, Draft>(StringComparer.Ordinal);

        Draft Card(string key, string? label, string? name)
        {
            if (!cards.TryGetValue(key, out var draft))
            {
                draft = new Draft(key, label);
                cards[key] = draft;
            }

            draft.Name ??= name is { Length: > 0 } ? name : null;
            return draft;
        }

        foreach (var client in connected)
        {
            if (KeyOf(client.Label, client.Name) is not { } key)
            {
                continue;
            }

            var draft = Card(key, Nonempty(client.Label), client.Name);
            draft.Connections++;
            draft.Sessions.Add(new McpClientSession(
                client.Folder is { Length: > 0 } folder ? EntryNameSanitizer.SanitizePath(folder, maximumLength: AttachClient.MaximumLength).Text : null,
                client.LastRequestAt,
                client.HasAsked)
            {
                Maker = client.Maker,
            });

            draft.Seen(client.LastRequestAt);
            draft.Maker = draft.Maker is { } other && other.Check != MakerCheck.Matches && client.Maker.Check != MakerCheck.Differs ? other : client.Maker;
        }

        foreach (var entry in audit)
        {
            if (!IsFromABridge(entry)
                || entry.Actor != AuditActor.Agent
                || !entry.BelongsTo(vaultKey, vaultId)
                || entry.At is not { } at
                || now - at > SeenWindow
                || KeyOf(entry.Label, entry.Name) is not { } key)
            {
                continue;
            }

            var seen = Card(key, Nonempty(entry.Label), entry.Name);
            seen.Seen(at);

            if (seen.Connections == 0 && entry.Asker is { } asker && (seen.MakerAt is null || at >= seen.MakerAt))
            {
                (seen.Maker, seen.MakerAt) = (AgentMaker.Of(entry.Label, asker), at);
            }
        }

        foreach (var agent in rules.Agents)
        {
            Card(agent.Name, agent.Name, null);
        }

        foreach (var finding in findings)
        {
            Card(finding.Tool.Id, finding.Tool.Id, null).Finding = finding;
        }

        var everyOther = cards.Remove(AgentNames.Any, out var star) ? star : new Draft(AgentNames.Any, AgentNames.Any);
        everyOther.Name = EveryOtherAgent;

        McpClientCard Built(Draft draft)
        {
            return new McpClientCard(
                draft.Key,
                (draft.Label is { } label ? McpClientCatalog.Find(label)?.DisplayName : null) ?? draft.Name ?? draft.Label ?? draft.Key,
                draft.Label,
                StdioKind,
                draft.Connections > 0 ? ClientStatus.Connected : ClientStatus.Idle,
                draft.Connections,
                draft.LastSeen)
            {
                Sessions = draft.Sessions,
                Maker = draft.Maker,
                Launch = draft.Finding?.Reading?.Launch,
                Configuration = draft.Finding?.Reading?.Path,
                Tool = draft.Finding?.Tool ?? McpClientCatalog.All.FirstOrDefault(known => string.Equals(known.Id, draft.Label, StringComparison.Ordinal)),
                Presence = draft.Finding?.Presence,
            };
        }

        return
        [
            .. cards.Values
                .Select(Built)
                .OrderBy(card => card.Status)
                .ThenBy(card => card.LastSeen is null)
                .ThenByDescending(card => card.LastSeen ?? DateTimeOffset.MinValue)
                .ThenBy(card => card.Presence is null)
                .ThenBy(card => card.Presence?.State != McpToolState.Connected)
                .ThenBy(card => CatalogueOrder(card.Tool))
                .ThenBy(card => card.Key, StringComparer.Ordinal),
            Built(everyOther),
        ];
    }

    /// <summary>How many distinct clients are attached.</summary>
    /// <param name="connected">The clients attached to the live session.</param>
    /// <returns>The number of distinct keys.</returns>
    public static int Count(IReadOnlyList<ConnectedClient> connected)
    {
        ArgumentNullException.ThrowIfNull(connected);

        return connected.Select(client => KeyOf(client.Label, client.Name)).OfType<string>().Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>A client's key: its label, else its name, else nothing to key it by.</summary>
    public static string? KeyOf(string? label, string? name) =>
        Nonempty(label) ?? (Nonempty(name) is { } named ? "name:" + named : null);

    private static string? Nonempty(string? text) => text is { Length: > 0 } ? text : null;

    private static int CatalogueOrder(McpClient? tool)
    {
        for (var i = 0; i < McpClientCatalog.All.Count; i++)
        {
            if (ReferenceEquals(McpClientCatalog.All[i], tool))
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    private sealed class Draft(string key, string? label)
    {
        internal string Key { get; } = key;

        internal string? Label { get; } = label;

        internal string? Name { get; set; }

        internal int Connections { get; set; }

        internal List<McpClientSession> Sessions { get; } = [];

        internal AgentMaker? Maker { get; set; }

        internal DateTimeOffset? MakerAt { get; set; }

        internal McpToolFinding? Finding { get; set; }

        internal DateTimeOffset? LastSeen { get; private set; }

        internal void Seen(DateTimeOffset at)
        {
            if (LastSeen is null || at > LastSeen)
            {
                LastSeen = at;
            }
        }
    }
}
