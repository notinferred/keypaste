using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

/// <summary>
/// Asks the owner to release a project's env set to a runner, which starts the command with it.
/// </summary>
/// <remarks>
/// The command and directory are what the person is shown; the owner runs nothing. They are the
/// runner's claim, and a program running as the same user could claim one command and run another
/// (THREATS.md T-30).
/// </remarks>
/// <param name="Project">The project whose set is asked for.</param>
/// <param name="Command">The command the runner will start, one argument per item.</param>
/// <param name="Directory">The directory it will start in.</param>
public sealed record EnvRequest(string Project, IReadOnlyList<string> Command, string Directory)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>The profile asked for; the default profile travels as the original <c>env</c> kind.</summary>
    public string Profile { get; init; } = EnvProfileNames.Default;

    /// <summary>The keys the runner will inject, or null for the whole set.</summary>
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>
    /// Each of <see cref="Keys"/>' variable IDs in the same order, null for a key its file names without one; null from a runner
    /// that sends none, whose keys resolve by name alone.
    /// </summary>
    public IReadOnlyList<string?>? Ids { get; init; }

    /// <summary>What a reference file makes of the set, as the runner claims it: <c>NAME ← KEY</c> and literal <c>NAME=value</c> lines; null outside reference-file mode.</summary>
    public IReadOnlyList<string>? FileLines { get; init; }

    /// <summary>The launch pass the app's Run confirmation issued for exactly this request, or null to ask the person.</summary>
    public string? Launch { get; init; }

    /// <summary>Whether an AI tool's marker is in the runner's environment (<see cref="Agents.AgentTools.Markers"/>). It only ever makes the run asked, since any program could leave it out.</summary>
    public bool UnderAgent { get; init; }

    /// <summary>The folder holding the <c>.env.keypaste</c> whose bytes <see cref="SealedFile"/> carries, which the person allows; null outside a folder's file.</summary>
    public string? Folder { get; init; }

    /// <summary>The folder's <c>.env.keypaste</c> exactly as read, which the owner verifies and resolves from; null outside a folder's file.</summary>
    public byte[]? SealedFile { get; init; }

    /// <summary>A description with the launch pass left out.</summary>
    /// <returns>The set asked for, never the pass.</returns>
    public override string ToString() =>
        $"EnvRequest {{ Project = {Project}, Profile = {Profile}, Launch = {(Launch is null ? "none" : "<redacted>")} }}";
}

/// <summary>The owner's answer to an <see cref="EnvRequest"/>: the whole set, or why none of it.</summary>
/// <param name="Set">The set, with its values only when its outcome is <see cref="EnvOutcome.Resolved"/>.</param>
/// <param name="Reason">keypaste's own words for a refusal, or empty.</param>
public sealed record EnvReply(EnvResolved Set, string Reason)
{
    /// <summary>A refusal's code, as its audit line records it, so a caller tells a busy approver or a cooldown from a person's Deny; null when none was sent.</summary>
    public AuditMethod? Refusal { get; init; }

    /// <summary>A description with every value left out.</summary>
    /// <returns>The outcome, and never a value.</returns>
    public override string ToString() => $"EnvReply {{ Outcome = {Set.Outcome}, Variables = {Set.Variables.Count} }}";
}
