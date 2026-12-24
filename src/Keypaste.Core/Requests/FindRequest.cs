using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

/// <summary>An agent's search of the items its bridge exposes.</summary>
/// <param name="Exposure">The globs the bridge was configured with, applied again by the approver.</param>
/// <param name="Text">Text to find, as the agent wrote it, or null.</param>
/// <param name="Host">A host or URL, as the agent wrote it, or null.</param>
/// <param name="Kind">The kind of item, or null for any.</param>
/// <param name="RelatedTo">An entry's handle the items found are linked to, as the agent wrote it, or null.</param>
public sealed record FindRequest(IReadOnlyList<string> Exposure, string? Text, string? Host, ItemKind? Kind, string? RelatedTo)
{
    /// <summary>The bridge's <c>--client-label</c>, raw, as <see cref="NamesRequest.ClientLabel"/> is.</summary>
    public string? ClientLabel { get; init; }

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <summary>A project the items found are members of, as the agent wrote it, or null.</summary>
    public string? Project { get; init; }

    /// <summary>Whether it waits while another program's save to the vault waits to be reloaded; a bridge serving several vaults asks each without waiting first.</summary>
    public bool Waits { get; init; } = true;

    /// <summary>How many of the best matches earlier pages of the same search gave.</summary>
    public int Skip { get; init; }

    /// <summary>The handle of the last item those pages gave (<see cref="AccessQuery.After"/>).</summary>
    public string? After { get; init; }

    /// <summary>The most items the reply names.</summary>
    public int Limit { get; init; } = AccessIndex.MaximumResults;

    /// <summary>Whether the bridge will say which of the items its answer to the agent names (<see cref="ShownRequest"/>), as one that searched several vaults does.</summary>
    public bool Confirms { get; init; }

    /// <summary>What the agent searches for.</summary>
    public AccessQuery Query => new(Text, Host, Kind, RelatedTo, Project) { Skip = Skip, After = After };
}

/// <summary>The items a search found inside the exposure, each with its links, or why there are none.</summary>
/// <param name="VaultUnlocked">Whether a vault was open and the search was made.</param>
/// <param name="Found">The raw, unsanitized items, best first, at most <see cref="FindRequest.Limit"/>. Sanitizing is the bridge's job.</param>
/// <param name="Reason">Why nothing was searched, when nothing was. keypaste's own words, not an agent's.</param>
/// <param name="Complete">Whether these, with those passed over, are all the items that matched; as with <see cref="NamesReply.Complete"/>, it has no default.</param>
public sealed record FindReply(
    bool VaultUnlocked,
    IReadOnlyList<FoundAccess> Found,
    string Reason,
    bool Complete)
{
    /// <summary>How many items matched in all.</summary>
    public int Matched { get; init; }

    /// <summary>How many of those come before <see cref="Found"/>, which is not always <see cref="FindRequest.Skip"/> once the vault has changed.</summary>
    public int Passed { get; init; }

    /// <summary>The projects the items found are members of, raw, at most <see cref="AccessIndex.MaximumProjects"/>; empty when nothing was found.</summary>
    public IReadOnlyList<AccessProject> Projects { get; init; } = [];

    /// <summary>The session that answered, or null when none did.</summary>
    public string? Session { get; init; }

    /// <summary>The ID of the search's line, which the bridge names it by in its <see cref="ShownRequest"/>; null unless the request <see cref="FindRequest.Confirms"/>.</summary>
    public string? Request { get; init; }

    /// <summary>Why nothing was searched, when the reason has a word of its own; null reads as the vault being locked.</summary>
    public AuditMethod? Refusal { get; init; }

    /// <summary>Whether the process that answered recorded this request in its audit log before replying.</summary>
    /// <remarks>A frame without it reads as not recorded, the fail-closed reading.</remarks>
    public bool Recorded { get; init; }
}
