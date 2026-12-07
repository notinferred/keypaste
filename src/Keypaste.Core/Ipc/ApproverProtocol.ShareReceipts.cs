using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Core.Approval;

namespace Keypaste.Core.Ipc;

// A terminal's receipt for a share link the owner handed it, so a link no terminal received is ended rather than left open.
public static partial class ApproverProtocol
{
    internal const string ShareReceivedKind = "share-received";

    /// <summary>Encodes a terminal's receipt for a share link.</summary>
    /// <param name="request">The receipt.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ShareReceivedRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new ShareReceivedRequestFrame(request), Wire.ShareReceivedRequestFrame);
    }

    /// <summary>Encodes whether the owner took a receipt.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ShareReceivedReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new ShareReceivedReplyFrame(reply), Wire.ShareReceivedReplyFrame);
    }

    /// <summary>Decodes a terminal's receipt for a share link.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded receipt.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed receipt naming a link.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ShareReceivedRequest? request)
    {
        request = TryAttached(frame, ShareReceivedKind, out var vault, out var session, out var root)
            && TryString(root, "id", out var id)
            && id.Length is > 0 and <= CredentialRequestRules.MaximumEntryLength
                ? new ShareReceivedRequest(id) { Vault = vault, Session = session }
                : null;

        return request is not null;
    }

    /// <summary>Decodes whether the owner took a receipt.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ShareReceivedReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, ShareReceivedKind) || !TryBoolean(root, "taken", out var taken))
            {
                return false;
            }

            reply = new ShareReceivedReply(taken);
            return true;
        }
    }
}

internal sealed class ShareReceivedRequestFrame(ShareReceivedRequest request)
{
    public int V { get; } = ApproverProtocol.Version;
    public string Kind { get; } = ApproverProtocol.ShareReceivedKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Id => request.Id;
}

internal sealed class ShareReceivedReplyFrame(ShareReceivedReply reply)
{
    public int V { get; } = ApproverProtocol.Version;
    public string Kind { get; } = ApproverProtocol.ShareReceivedKind;
    public bool Taken => reply.Taken;
}
