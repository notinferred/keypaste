using Keypaste.Core.Audit;

namespace Keypaste.Core.Requests;

/// <summary>A bridge asking the owner, just before it writes a value it was given to its agent, whether it still may.</summary>
/// <remarks>Answered once, on the connection the value came on, and never carrying the value.</remarks>
/// <param name="Id">The release, by the ID its reply gave.</param>
public sealed record HandOverRequest(string Id)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;
}

/// <summary>Whether a bridge may write the value to its agent.</summary>
/// <param name="Allowed">Whether it may; anything but a yes means none of it is written.</param>
/// <param name="Method">What stopped it, or how it was allowed.</param>
/// <param name="Reason">Why not, in keypaste's own words; otherwise empty.</param>
/// <param name="Recorded">Whether the owner's log says a stopped value was not given.</param>
public sealed record HandOverReply(bool Allowed, AuditMethod Method, string Reason, bool Recorded);
