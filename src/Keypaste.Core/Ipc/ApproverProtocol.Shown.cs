using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;

using static Keypaste.Core.Ipc.ApproverWire;

namespace Keypaste.Core.Ipc;

// What a bridge that searched several vaults tells each owner of its answer: handles, never a name, a UUID or a value.
public static partial class ApproverProtocol
{
    /// <summary>Encodes which items a search's answer names.</summary>
    /// <param name="request">The search and the items' handles.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ShownRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new ShownRequestFrame(request), Wire.ShownRequestFrame);
    }

    /// <summary>Encodes whether that was recorded.</summary>
    /// <param name="reply">The owner's word.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ShownReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new ShownReplyFrame(reply), Wire.ShownReplyFrame);
    }

    /// <summary>Decodes which items a search's answer names.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame named a request and no more handles than one search can give, each shaped like one.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ShownRequest? request)
    {
        request = TryAttached(frame, ShownKind, out var vault, out var session, out var root)
            && TryString(root, "request", out var id)
            && AuditRequest.IsId(id)
            && TryStrings(root, "handles", out var handles)
            && handles.Count <= ShownRequest.MaximumHandles
            && handles.All(EntryHandle.LooksLikeHandle)
                ? new ShownRequest(id, handles) { Vault = vault, Session = session }
                : null;

        return request is not null;
    }

    /// <summary>Decodes whether that was recorded.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ShownReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, ShownKind) || !TryBoolean(root, "recorded", out var recorded))
            {
                return false;
            }

            reply = new ShownReply(recorded, Optional(root, "reason") ?? string.Empty);
            return true;
        }
    }
}

internal sealed class ShownRequestFrame(ShownRequest request)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ShownKind;
    public string Vault => request.Vault;
    public string Session => request.Session;
    public string Request => request.Request;
    public IReadOnlyList<string> Handles => request.Handles;
}

internal sealed class ShownReplyFrame(ShownReply reply)
{
    public int V { get; } = ApproverWire.Version;
    public string Kind { get; } = ApproverWire.ShownKind;
    public bool Recorded => reply.Recorded;
    public string Reason => reply.Reason;
}
