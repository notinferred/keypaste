using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

/// <summary>
/// Asks the owner to make a terminal's edit to its vault's items, which it checks again itself, puts
/// to the person and saves under its claim.
/// </summary>
/// <param name="Edit">The edit, carrying the new values it writes and never a master password.</param>
/// <remarks><see cref="ToString"/> names the verb only, so no interpolated request can print a value.</remarks>
public sealed record EditRequest(TerminalEdit Edit)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>
    /// The folder holding the <c>.env.keypaste</c> whose bytes <see cref="SealedFile"/> carries, when the folder's file chooses the
    /// project of a project verb's edit, which then names none; null otherwise.
    /// </summary>
    public string? Folder { get; init; }

    /// <summary>The folder's <c>.env.keypaste</c> exactly as read, which the owner verifies and takes the edit's project from; null otherwise.</summary>
    public byte[]? SealedFile { get; init; }

    /// <inheritdoc/>
    public override string ToString() => $"edit: {Edit}";
}

/// <summary>What became of a terminal's edit.</summary>
/// <param name="Decision">Whether it was made.</param>
/// <param name="Method">How it was decided: <see cref="AuditMethod.Prompt"/> for the person's answer, <see cref="AuditMethod.Unchanged"/> when nothing needed writing, or a refusal's method.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record EditReply(AuditDecision Decision, AuditMethod Method, string Reason)
{
    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }

    /// <summary>Why the edit could not be made as asked, when the vault refused it rather than a person or the session.</summary>
    public EditRefusalKind? Refusal { get; init; }

    /// <summary>What was changed, or what the vault already held; null when nothing was decided.</summary>
    public EditDone? Done { get; init; }
}
