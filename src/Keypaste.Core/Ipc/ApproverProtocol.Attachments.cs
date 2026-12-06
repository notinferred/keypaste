using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Core.Editing;
using Keypaste.Infrastructure;

namespace Keypaste.Core.Ipc;

// The parts of a file a terminal's set --attach sends ahead of its edit, since a file may be larger than one frame.
public static partial class ApproverProtocol
{
    internal const string AttachmentPartKind = "attachment-part";

    /// <summary>The most bytes one part of a terminal's file carries: 32 KiB in base64, leaving the rest of a frame for its vault's path.</summary>
    public const int MaximumAttachmentPartBytes = 24 * 1024;

    /// <summary>Encodes one part of a terminal's file.</summary>
    /// <param name="request">The part, and the attachment it is sent under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is null.</exception>
    public static byte[] Encode(AttachmentPartRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new AttachmentPartRequestFrame(request), Wire.AttachmentPartRequestFrame);
    }

    /// <summary>Whether a part fits the one frame a request may take, which a vault path of thousands of escaped characters could prevent.</summary>
    /// <param name="request">The part.</param>
    /// <returns><see langword="true"/> when its frame is at most <see cref="MessageFramer.MaximumPayloadBytes"/>.</returns>
    public static bool Fits(AttachmentPartRequest request)
    {
        var frame = Encode(request);
        var fits = frame.Length <= MessageFramer.MaximumPayloadBytes;
        CryptographicOperations.ZeroMemory(frame);
        return fits;
    }

    /// <summary>Encodes whether the owner holds a part.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reply"/> is null.</exception>
    public static byte[] Encode(AttachmentPartReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new AttachmentPartReplyFrame(reply), Wire.AttachmentPartReplyFrame);
    }

    /// <summary>Decodes one part of a terminal's file.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded part, its place in the file still to be checked by the owner.</param>
    /// <returns>
    /// <see langword="true"/> when the frame was a well-formed part: between 1 and <see cref="MaximumAttachmentPartBytes"/> bytes that
    /// end within its total. A total over <see cref="EntryAttachment.MaximumSize"/> is the owner's to refuse in words.
    /// </returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out AttachmentPartRequest? request)
    {
        request = null;

        // Read from the parsed document rather than a copy of its root, which nothing could zero.
        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, AttachmentPartKind)
                || !TryString(root, "vault", out var vault)
                || !TryString(root, "session", out var session)
                || !TryInteger(root, "total", out var total)
                || !TryInteger(root, "offset", out var offset)
                || !root.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.String
                || !data.TryGetBytesFromBase64(out var bytes))
            {
                return false;
            }

            if (offset < 0
                || bytes.Length is 0 or > MaximumAttachmentPartBytes
                || (long)offset + bytes.Length > total)
            {
                CryptographicOperations.ZeroMemory(bytes);
                return false;
            }

            request = new AttachmentPartRequest(total, offset, bytes) { Vault = vault, Session = session };
            return true;
        }
    }

    /// <summary>Decodes whether the owner holds a part.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed part reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out AttachmentPartReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, AttachmentPartKind)
                || !TryBoolean(root, "accepted", out var accepted)
                || !TryInteger(root, "received", out var received)
                || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            EditRefusalKind? refusal = null;

            if (root.TryGetProperty("refusal", out _))
            {
                if (!TryString(root, "refusal", out var refusalWord) || !TryRefusal(refusalWord, out var kind))
                {
                    return false;
                }

                refusal = kind;
            }

            reply = new AttachmentPartReply(accepted, received, reason) { Refusal = refusal };
            return true;
        }
    }
}

internal sealed class AttachmentPartRequestFrame(AttachmentPartRequest request)
{
    public int V { get; } = ApproverProtocol.Version;
    public string Kind { get; } = ApproverProtocol.AttachmentPartKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public int Total => request.Total;
    public int Offset => request.Offset;

    // Written as base64 straight from the bytes, so no string copy of the file is left behind.
    public byte[] Data => request.Data;
}

internal sealed class AttachmentPartReplyFrame(AttachmentPartReply reply)
{
    public int V { get; } = ApproverProtocol.Version;
    public string Kind { get; } = ApproverProtocol.AttachmentPartKind;
    public bool Accepted => reply.Accepted;
    public int Received => reply.Received;
    public string Reason => reply.Reason;
    public string? Refusal => reply.Refusal is { } kind ? ApproverProtocol.RefusalWord(kind) : null;
}
