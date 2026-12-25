using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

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
