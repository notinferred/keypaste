using Keypaste.Messages.Ipc;
using Keypaste.Messages.Requests;

namespace Keypaste.Core.Ownership;

// A terminal's set --attach: the file's parts, one file at a time across the app, held until its edit on the same connection takes them, which is then decided as every edit is.
public sealed partial class SessionAuthority
{
    private AttachmentStaging _staged = new();

    /// <summary>
    /// What sets this authority's connections apart in a staging every vault of the app shares, since each vault's listener
    /// numbers its own connections from one.
    /// </summary>
    private readonly string _stagingPrefix = Guid.NewGuid().ToString("N") + "/";

    /// <summary>Where a terminal's file is held, which the vaults of one app share; one of its own by default.</summary>
    internal AttachmentStaging Staging
    {
        get => _staged;
        init => _staged = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>How many files of a terminal's are held: zero or one.</summary>
    internal int StagedFiles => _staged.Held;

    /// <inheritdoc/>
    /// <remarks>
    /// Admitted as a terminal's edit is and answered without asking anybody or recording a line, since a part changes and
    /// releases nothing: the edit that takes the file is what is asked about and recorded. A file over
    /// <see cref="EntryAttachment.MaximumSize"/> is refused before anything is held.
    /// </remarks>
    public ValueTask<AttachmentPartReply> AddAttachmentPartAsync(AttachmentPartRequest request, string connectionId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(connectionId);

        var slot = Slot(connectionId);

        if (!TryAdmit(request.Vault, request.Session, connectionId, out var admitted, out var refusal))
        {
            _staged.Discard(slot);
            return ValueTask.FromResult(new AttachmentPartReply(false, 0, refusal.Reason));
        }

        if (_editor is null)
        {
            return ValueTask.FromResult(new AttachmentPartReply(false, 0, IApproverHandler.TakesNoTerminalEdits));
        }

        if (request.Total > EntryAttachment.MaximumSize)
        {
            _staged.Discard(slot);
            return ValueTask.FromResult(new AttachmentPartReply(false, 0, $"the file is larger than {EntryAttachment.MaximumSize / (1024 * 1024)} MiB, the most keypaste attaches")
            {
                Refusal = EditRefusalKind.Invalid,
            });
        }

        var reply = _staged.Add(slot, request.Session, request);

        // A lock frees the file at once, rather than leaving it for the connection's end or the next sender's takeover.
        if (reply.Accepted && request.Offset == 0)
        {
            admitted.Ended.Register(() => _staged.Discard(slot));
        }

        return ValueTask.FromResult(reply);
    }

    /// <summary>A connection's key in the staging the app's vaults share.</summary>
    private string Slot(string connectionId) => _stagingPrefix + connectionId;

    /// <summary>Zeroes and releases the file a connection that ended was sending.</summary>
    private void DiscardStaged(string connectionId) => _staged.Discard(Slot(connectionId));

    /// <summary>Joins the file a connection sent to the <c>set --attach</c> edit that names it, which zeroes the file once disposed.</summary>
    /// <remarks>Any other edit is left as it is; the edit's own check refuses a file that did not arrive whole or is not the one it names.</remarks>
    private StagedContent JoinFile(ref EditRequest request, string connectionId)
    {
        if (request.Edit is not AttachFile { Content: null } attach)
        {
            return default;
        }

        var bytes = _staged.Take(Slot(connectionId), request.Session);
        request = request with { Edit = attach with { Content = bytes } };
        return new StagedContent(bytes);
    }

    /// <summary>A file's bytes, zeroed once the edit that took them is decided.</summary>
    private readonly struct StagedContent(byte[]? bytes) : IDisposable
    {
        public void Dispose() => CryptographicOperations.ZeroMemory(bytes);
    }
}
