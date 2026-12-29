using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;

using static Keypaste.Core.Ipc.ApproverWire;

namespace Keypaste.Core.Ipc;

// What a bridge asks before it writes a value to its agent: the release's ID, never the value or what it is of.
public static partial class ApproverProtocol
{
    /// <summary>Encodes a bridge's question whether it may write the value it was given.</summary>
    /// <param name="request">The release.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(HandOverRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new HandOverRequestFrame(request), Wire.HandOverRequestFrame);
    }

    /// <summary>Encodes the owner's answer.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(HandOverReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new HandOverReplyFrame(reply), Wire.HandOverReplyFrame);
    }

    /// <summary>Decodes a bridge's question whether it may write the value it was given.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame named a release by an ID shaped like one.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out HandOverRequest? request)
    {
        request = TryAttached(frame, HandOverKind, out var vault, out var session, out var root)
            && TryString(root, "release", out var id)
            && AuditRequest.IsId(id)
                ? new HandOverRequest(id) { Vault = vault, Session = session }
                : null;

        return request is not null;
    }

    /// <summary>Decodes the owner's answer.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out HandOverReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, HandOverKind) || !TryBoolean(root, "allowed", out var allowed) || !TryInteger(root, "method", out var method))
            {
                return false;
            }

            reply = new HandOverReply(
                allowed,
                Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed,
                Optional(root, "reason") ?? string.Empty,
                TrueOnly(root, "recorded"));

            return true;
        }
    }
}

internal sealed class HandOverRequestFrame(HandOverRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.HandOverKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Release => request.Id;
}

internal sealed class HandOverReplyFrame(HandOverReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.HandOverKind;
    public bool Allowed => reply.Allowed;
    public int Method => (int)reply.Method;
    public string Reason => reply.Reason;
    public bool Recorded => reply.Recorded;
}
