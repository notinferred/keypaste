namespace Keypaste.Core.Clients;

/// <summary>A bridge attached to the live session, as it described its client (display only, THREATS.md T-3).</summary>
/// <param name="ConnectionId">The owner's id for the connection.</param>
/// <param name="Name">What the client called itself, or null.</param>
/// <param name="Version">What version it claimed, or null.</param>
/// <param name="Label">The bridge's <c>--client-label</c>, or null.</param>
/// <param name="AttachedAt">When it attached.</param>
/// <param name="LastRequestAt">When it last asked for anything, or attached when <see cref="HasAsked"/> is false.</param>
public sealed record ConnectedClient(
    string ConnectionId,
    string? Name,
    string? Version,
    string? Label,
    DateTimeOffset AttachedAt,
    DateTimeOffset LastRequestAt)
{
    private const int _maximumNameLength = 64;

    /// <summary>The folder it said it runs in, or null; display only (T-3).</summary>
    public string? Folder { get; init; }

    /// <summary>Who made the program at the other end of its bridge's input.</summary>
    public AgentMaker Maker { get; init; } = AgentMaker.Unknown;

    /// <summary>The run of that program, or null where the system didn't say.</summary>
    public Local.InputPeer? Run { get; init; }

    /// <summary>Who its requests are decided as.</summary>
    public Agents.AskingAgent Asking => new(Label, ConnectionId) { Maker = Maker, Run = Run };

    /// <summary>Whether it has asked for anything in this session; without, the AI tool only has keypaste loaded.</summary>
    public bool HasAsked { get; init; }

    /// <summary>The globs it said it answers with when it attached, or empty when it said none.</summary>
    public IReadOnlyList<string> Exposure { get; init; } = [];

    /// <summary>How a screen and a narration name a client: its label, else its name, sanitized, else <c>an unnamed agent</c>.</summary>
    /// <param name="label">Its label, or null.</param>
    /// <param name="name">What it called itself, or null.</param>
    /// <returns>The name to show.</returns>
    public static string Named(string? label, string? name) =>
        label is { Length: > 0 } ? EntryNameSanitizer.Sanitize(label, _maximumNameLength).Text
        : name is { Length: > 0 } ? EntryNameSanitizer.Sanitize(name, _maximumNameLength).Text
        : "an unnamed agent";
}
