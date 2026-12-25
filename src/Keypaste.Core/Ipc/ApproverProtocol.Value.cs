using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Keypaste.Core.Audit;
using Keypaste.Core.Requests;
using Keypaste.Infrastructure;

using static Keypaste.Core.Ipc.ApproverWire;

namespace Keypaste.Core.Ipc;

// An agent's request for a value by what it is for, and what became of it: no frame carries a value the person typed.
public static partial class ApproverProtocol
{
    /// <summary>Encodes an agent's request for a value.</summary>
    /// <param name="request">What it asks for and why, and the attachment it is made under.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ValueRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return JsonSerializer.SerializeToUtf8Bytes(new ValueRequestFrame(request), Wire.ValueRequestFrame);
    }

    /// <summary>Encodes what became of a request for a value; one too large for a frame is sent as a refusal saying so, without the value.</summary>
    /// <param name="reply">The answer.</param>
    /// <returns>The frame's bytes, without a delimiter.</returns>
    public static byte[] Encode(ValueReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        var frame = JsonSerializer.SerializeToUtf8Bytes(new ValueReplyFrame(reply), Wire.ValueReplyFrame);

        return frame.Length <= MessageFramer.MaximumPayloadBytes
            ? frame
            : JsonSerializer.SerializeToUtf8Bytes(
                new ValueReplyFrame(new ValueReply(AuditDecision.Denied, AuditMethod.Undeliverable, Oversized) { Recorded = reply.Recorded, Session = reply.Session }),
                Wire.ValueReplyFrame);
    }

    /// <summary>Whether <see cref="Encode(ValueReply)"/> would send this reply as it is.</summary>
    /// <param name="reply">The reply as it will be sent.</param>
    /// <returns>True when it fits one frame.</returns>
    internal static bool Fits(ValueReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);

        return JsonSerializer.SerializeToUtf8Bytes(new ValueReplyFrame(reply), Wire.ValueReplyFrame).Length <= MessageFramer.MaximumPayloadBytes;
    }

    /// <summary>Decodes an agent's request for a value.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="request">The decoded request.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed value request.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ValueRequest? request)
    {
        request = TryAttached(frame, ValueKind, out var vault, out var session, out var root)
            && TryString(root, "project", out var project)
            && TryString(root, "stage", out var stage)
            && TryString(root, "variable", out var variable)
            && TryString(root, "variable_id", out var variableId)
            && TryString(root, "item", out var item)
            && TryString(root, "field", out var field)
            && TryString(root, "reason", out var reason)
            && TryStrings(root, "exposure", out var exposure)
            && TryOptionalBoolean(root, "allow_run", out var allowRun)
                ? new ValueRequest
                {
                    Project = project,
                    Stage = stage,
                    Variable = variable,
                    VariableId = variableId,
                    Item = item,
                    Field = field,
                    Reason = reason,
                    Exposure = exposure,
                    ClientName = Optional(root, "client"),
                    ClientVersion = Optional(root, "client_version"),
                    ClientLabel = Optional(root, "client_label"),
                    Waits = Waits(root),
                    AllowRun = allowRun,
                    Vault = vault,
                    Session = session,
                }
                : null;

        return request is not null;
    }

    /// <summary>Decodes what became of a request for a value.</summary>
    /// <param name="frame">The frame's bytes.</param>
    /// <param name="reply">The decoded reply.</param>
    /// <returns><see langword="true"/> when the frame was a well-formed value reply.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> frame, [NotNullWhen(true)] out ValueReply? reply)
    {
        reply = null;

        if (!TryParse(frame, out var document))
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;

            if (!IsKind(root, ValueKind)
                || !TryString(root, "decision", out var decision)
                || !TryInteger(root, "method", out var method)
                || !TryInteger(root, "outcome", out var outcome)
                || !TryString(root, "reason", out var reason))
            {
                return false;
            }

            var granted = string.Equals(decision, "granted", StringComparison.Ordinal);
            var known = Enum.IsDefined((ValueOutcome)outcome) ? (ValueOutcome)outcome : ValueOutcome.None;

            reply = new ValueReply(
                granted ? AuditDecision.Granted : AuditDecision.Denied,
                Enum.IsDefined((AuditMethod)method) ? (AuditMethod)method : AuditMethod.Failed,
                reason)
            {
                Outcome = granted ? known : ValueOutcome.None,
                Recorded = TrueOnly(root, "recorded"),
                Session = Optional(root, "session"),
                Reference = Optional(root, "reference"),
                Where = Optional(root, "where"),

                // Only a stored value released as a field's request is ever carried.
                Value = granted && known == ValueOutcome.Released ? Optional(root, "value") : null,
            };

            return true;
        }
    }
}
