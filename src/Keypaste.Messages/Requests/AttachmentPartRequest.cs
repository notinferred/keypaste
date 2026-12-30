namespace Keypaste.Messages.Requests;

/// <summary>
/// One part of the file a terminal's <c>set --attach</c> writes, sent ahead of its edit on the same connection because the
/// file may be larger than one frame.
/// </summary>
/// <param name="Total">The whole file's length in bytes, the same in every part.</param>
/// <param name="Offset">Where this part starts, which is how many bytes the parts before it held.</param>
/// <param name="Data">This part's bytes, at most the part size the pipe protocol allows.</param>
/// <remarks><see cref="ToString"/> names the offset and length only, so no interpolated request prints the file.</remarks>
public sealed record AttachmentPartRequest(int Total, int Offset, byte[] Data)
{
    /// <summary>The vault this connection attached to.</summary>
    public string Vault { get; init; } = string.Empty;

    /// <summary>The session this connection attached to.</summary>
    public string Session { get; init; } = string.Empty;

    /// <inheritdoc/>
    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"attachment part: {Data.Length} bytes at {Offset} of {Total}");
}

/// <summary>Whether the owner holds a part of a terminal's file, and how much of the file it holds so far.</summary>
/// <param name="Accepted">Whether the part was taken.</param>
/// <param name="Received">How many of the file's bytes the owner holds for this connection; none once a part is refused.</param>
/// <param name="Reason">keypaste's own words; empty for a part taken.</param>
public sealed record AttachmentPartReply(bool Accepted, int Received, string Reason)
{
    /// <summary>Why the file can't be written as sent, as an edit naming it would be refused; null otherwise.</summary>
    public EditRefusalKind? Refusal { get; init; }
}
