namespace Keypaste.Messages.Requests;

/// <summary>A bridge telling an owner which of the items a search sent it are in the answer the agent gets.</summary>
/// <remarks>Only a bridge that searched several vaults sends it, since one owner cannot know how much of its reply is left once the best of every vault's is taken.</remarks>
/// <param name="Request">The search, by the ID its <see cref="FindReply.Request"/> gave.</param>
/// <param name="Handles">The handle of each item the answer names, those found before those only linked to them; empty when it names none.</param>
public sealed record ShownRequest(string Request, IReadOnlyList<string> Handles)
{
    /// <summary>The most items one answer to a search can name.</summary>
    internal const int MaximumHandles = AccessQuery.MaximumResults * (1 + AccessQuery.MaximumLinks);

    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Whether an owner recorded what a search's answer names, without which the bridge gives the agent no answer.</summary>
/// <param name="Recorded">Whether its line was written.</param>
/// <param name="Reason">Why not, in keypaste's own words; otherwise empty.</param>
public sealed record ShownReply(bool Recorded, string Reason);
