using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

/// <summary>
/// A request for the entry names an agent may be shown. It carries nothing, deliberately.
/// </summary>
/// <remarks>
/// <c>list_entry_names</c> takes no arguments (THREATS.md T-4), so there is nothing agent-controlled
/// to forward and no parameter that could be coaxed into widening the listing. The exposure comes
/// from the bridge's own configuration, not from the call.
/// </remarks>
/// <param name="Exposure">The globs the bridge was configured with, applied again by the approver.</param>
public sealed record NamesRequest(IReadOnlyList<string> Exposure)
{
    /// <summary>The bridge's <c>--client-label</c>, raw, as <see cref="CredentialRequest.ClientLabel"/> is: what the agent can see follows its settings.</summary>
    public string? ClientLabel { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>Whether it waits while another program's save to the vault waits to be reloaded; a bridge serving several vaults asks each without waiting first.</summary>
    public bool Waits { get; init; } = true;

    /// <summary>Whether the bridge asks only to find which of its vaults holds an item, and shows the agent none of the names; an app that doesn't know it records a listing.</summary>
    public bool Locates { get; init; }
}

/// <summary>The entries the approver is willing to have shown, or why there are none.</summary>
/// <param name="VaultUnlocked">Whether a vault was open at all.</param>
/// <param name="Names">The raw, unsanitized entries inside the exposure, each with the fields its reach covers and its project tags. Sanitizing is the bridge's job.</param>
/// <param name="Reason">Why the list is empty, when it is. keypaste's own words, not an agent's.</param>
/// <param name="Complete">Whether these are all the names there were.</param>
/// <remarks>
/// <para>
/// <b><paramref name="Complete"/> has no default, deliberately.</b> One reply fits one frame, so a
/// listing can be cut short by how long its names are, and a reply that leaves names out must say
/// so — an agent told nothing assumes it has the lot. A defaulted <c>true</c> would compile every
/// existing construction unchanged, which is precisely how a future path forgets to say otherwise.
/// </para>
/// <para>
/// Each layer may lower it and none may raise it: the encoder drops what will not fit and clears
/// this, and the bridge reports whatever it was told.
/// </para>
/// </remarks>
public sealed record NamesReply(
    bool VaultUnlocked,
    IReadOnlyList<ListedEntry> Names,
    string Reason,
    bool Complete)
{
    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>
    /// Why an unlocked vault named nothing, when the reason has a word of its own; null reads as the
    /// vault being locked, as before this existed.
    /// </summary>
    public AuditMethod? Refusal { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }
}
