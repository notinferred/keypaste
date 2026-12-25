using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

/// <summary>What a change to this computer's agent rules does to one agent, or to Every agent.</summary>
public enum RulesChangeKind
{
    /// <summary>Lets it ask to run commands, each run still asked.</summary>
    RunOn = 0,

    /// <summary>Stops it running commands.</summary>
    RunOff = 1,

    /// <summary>Forgets it, which turns its run off.</summary>
    Remove = 2,

    /// <summary>Sets its own rule for one category to Ask, Block or what Settings sets, never to more without asking; the target is <c>category=rule</c>.</summary>
    Set = 3,

    /// <summary>Forgets one of its Always allow answers or picks; the target is the answer's key.</summary>
    Forget = 4,

    /// <summary>Lets every agent without a run switch of its own ask to run commands, once the person at the owner confirms it; names no agent.</summary>
    EveryRunOn = 5,

    /// <summary>Stops every agent without a run switch of its own running commands; names no agent.</summary>
    EveryRunOff = 6,

    /// <summary>Starts the vault's rules over while keypaste isn't using them, keeping the old file, once the person at the owner confirms it; names no agent.</summary>
    StartOver = 7,
}

/// <summary>Asks the owner to change one agent, or Every agent, in this computer's rules, which only the owner can seal.</summary>
/// <param name="Agent">The agent's name, its bridge's <c>--client-label</c>; empty for a change to Every agent.</param>
/// <param name="Change">What changes.</param>
public sealed record RulesChangeRequest(string Agent, RulesChangeKind Change)
{
    /// <summary>What a <see cref="RulesChangeKind.Set"/> or <see cref="RulesChangeKind.Forget"/> names, otherwise empty.</summary>
    public string Target { get; init; } = string.Empty;

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Whether the change is to Every agent, naming no agent.</summary>
    public bool IsEveryAgent => Change is RulesChangeKind.EveryRunOn or RulesChangeKind.EveryRunOff or RulesChangeKind.StartOver;
}

/// <summary>What became of a change to this computer's agent rules.</summary>
/// <param name="Changed">Whether the rules now hold it, sealed.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record RulesChangeReply(bool Changed, string Reason)
{
    /// <summary>Whether the owner recorded the change in its log.</summary>
    public bool Recorded { get; init; }

    /// <summary>A refusal's code, as its audit line records it, so a terminal tells a person's Deny from a failure; null when none was sent.</summary>
    public AuditMethod? Refusal { get; init; }
}
