namespace Keypaste.Core.Agents;

/// <summary>What an agent may do with a key.</summary>
[Flags]
public enum AccessActions
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Get the value itself, into its conversation.</summary>
    Read = 1,

    /// <summary>Run a command that has it, without seeing it.</summary>
    Commands = 2,

    /// <summary>Send a web request that carries it, without seeing it.</summary>
    WebRequests = 4,

    /// <summary>Use it without seeing it, either way.</summary>
    Use = Commands | WebRequests,
}

/// <summary>Where a sentence applies. Each part that is set narrows it, and one with none set is everywhere.</summary>
public sealed record AccessPlace
{
    /// <summary>Everywhere.</summary>
    public static AccessPlace Everywhere { get; } = new();

    /// <summary>One vault, by its key.</summary>
    public string? Vault { get; init; }

    /// <summary>One project, by name.</summary>
    public string? Project { get; init; }

    /// <summary>One stage, by name.</summary>
    public string? Stage { get; init; }

    /// <summary>Only what is used in a stage marked for asking.</summary>
    public bool Production { get; init; }

    /// <summary>One item, by its UUID as hex.</summary>
    public string? Item { get; init; }

    /// <summary>One field of <see cref="Item"/>.</summary>
    public RequestSubject? Field { get; init; }
}

/// <summary>One sentence about access: who may do what, where, with which kind of value, and whether they are asked.</summary>
/// <param name="Agent">The agent it is an override for, or null for all agents.</param>
/// <param name="Actions">What it is about.</param>
/// <param name="Place">Where.</param>
/// <param name="Kind">The kind of value, or null for every kind.</param>
/// <param name="Answer"><see cref="AccessRule.Allow"/> is without asking, and <see cref="AccessRule.Block"/> is never.</param>
public sealed record AccessSentence(string? Agent, AccessActions Actions, AccessPlace Place, RuledType? Kind, AccessRule Answer);

/// <summary>One stage of a project a key is used in.</summary>
/// <param name="Project">The project.</param>
/// <param name="Stage">The stage.</param>
/// <param name="IsMarked">Whether the stage is marked for asking, as production is.</param>
public sealed record KeyStage(string Project, string Stage, bool IsMarked);

/// <summary>One request, as sentences are read against it.</summary>
/// <param name="Agent">The asking agent's name, or null when it has none.</param>
/// <param name="Action">The one thing asked for.</param>
/// <param name="Vault">The vault's key.</param>
/// <param name="Item">The item's UUID as hex.</param>
/// <param name="Field">The field.</param>
/// <param name="Kind">The kind of value it holds.</param>
/// <param name="Stages">Every stage the key is used in, whichever one the agent named.</param>
public sealed record AccessRequest(string? Agent, AccessActions Action, string Vault, string Item, RequestSubject Field, RuledType Kind, IReadOnlyList<KeyStage> Stages)
{
    /// <summary>The stage the agent asked for the key in, or null when it named none.</summary>
    public KeyStage? AskedIn { get; init; }

    /// <summary>Whether the key is used in a stage marked for asking, which makes it a production key wherever else it is used.</summary>
    public bool IsProduction => Stages.Any(stage => stage.IsMarked);
}
