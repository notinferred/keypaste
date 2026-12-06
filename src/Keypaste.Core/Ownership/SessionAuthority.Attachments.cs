using Keypaste.Core.Editing;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Ownership;

// A terminal's set --attach: the file's parts, one file at a time across the app, held until its edit on the same connection takes them, which is then decided as every edit is.
public sealed partial class SessionAuthority
{
    private AttachmentStaging _staged = new();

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

        if (!TryAdmit(request.Vault, request.Session, connectionId, out _, out var refusal))
        {
            _staged.Discard(connectionId);
            return ValueTask.FromResult(new AttachmentPartReply(false, 0, refusal.Reason));
        }

        if (_editor is null)
        {
            return ValueTask.FromResult(new AttachmentPartReply(false, 0, IApproverHandler.TakesNoTerminalEdits));
        }

        if (request.Total > EntryAttachment.MaximumSize)
        {
            _staged.Discard(connectionId);
            return ValueTask.FromResult(new AttachmentPartReply(false, 0, $"the file is larger than {EntryAttachment.MaximumSize / (1024 * 1024)} MiB, the most keypaste attaches")
            {
                Refusal = EditRefusalKind.Invalid,
            });
        }

        return ValueTask.FromResult(_staged.Add(connectionId, request.Session, request));
    }

    /// <summary>Joins the file a connection sent to the <c>set --attach</c> edit that names it, which zeroes the file once disposed.</summary>
    /// <remarks>Any other edit is left as it is; the edit's own check refuses a file that did not arrive whole or is not the one it names.</remarks>
    private StagedContent JoinFile(ref EditRequest request, string connectionId)
    {
        if (request.Edit is not AttachFile { Content: null } attach)
        {
            return default;
        }

        var bytes = _staged.Take(connectionId, request.Session);
        request = request with { Edit = attach with { Content = bytes } };
        return new StagedContent(bytes);
    }

    /// <summary>A file's bytes, zeroed once the edit that took them is decided.</summary>
    private readonly struct StagedContent(byte[]? bytes) : IDisposable
    {
        public void Dispose() => CryptographicOperations.ZeroMemory(bytes);
    }
}
