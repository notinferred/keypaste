using Keypaste.Core.Audit;
using Keypaste.Core.Editing;

namespace Keypaste.Core.Requests;

/// <summary>Asks the owner whether the vault holds an item at the path a terminal names, so <c>keypaste set</c> knows to ask for a new item's password.</summary>
/// <param name="Name">The item's group and title, as the terminal typed them.</param>
public sealed record ItemExistsRequest(EntryName Name)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Whether the item a terminal named exists, or why the owner would not say.</summary>
/// <param name="Exists">Whether it exists; null when the owner refused to answer.</param>
/// <param name="Method"><see cref="AuditMethod.LookedUp"/> for an answer, or a refusal's method.</param>
/// <param name="Reason">keypaste's own words.</param>
public sealed record ItemExistsReply(bool? Exists, AuditMethod Method, string Reason)
{
    /// <summary>Whether the owner recorded the lookup in its audit log before replying.</summary>
    public bool Recorded { get; init; }

    /// <summary>Why the vault could not answer for the name, as an edit naming it would be refused; null otherwise.</summary>
    public EditRefusalKind? Refusal { get; init; }
}
