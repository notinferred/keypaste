using System.Security.Cryptography;
using Keypaste.Core;
using Keypaste.Core.Ipc;
using Keypaste.Core.Ownership;
using Keypaste.Core.Requests;

namespace Keypaste.Cli;

/// <summary>
/// Sends the vault's holder the file a <c>set --attach</c> writes, in parts that each fit one frame, ahead of the edit that
/// names it on the same connection.
/// </summary>
/// <remarks>
/// The holder keeps the parts for that edit alone and joins them to it only whole and matching its length and SHA-256, so
/// a transfer that stops part way writes nothing. An empty file sends no part.
/// </remarks>
internal static class OwnerFile
{
    /// <summary>How long the holder may take to take the whole file before the verb says it did not answer.</summary>
    private static readonly TimeSpan _sendBound = TimeSpan.FromSeconds(60);

    /// <summary>Sends the file's parts and says why when the holder did not take them all.</summary>
    /// <param name="client">The connection the edit goes on next.</param>
    /// <param name="file">The file's bytes.</param>
    /// <param name="request">The edit, for the vault and session its parts are sent under.</param>
    /// <param name="context">Where the reason goes.</param>
    /// <param name="holder">The app with the vault open.</param>
    /// <param name="verb">The verb, as a person types it.</param>
    /// <returns>Null once the holder holds the whole file, otherwise the verb's exit code.</returns>
    internal static async Task<int?> SendAsync(ApproverClient client, byte[] file, EditRequest request, CliContext context, VaultOwner holder, string verb)
    {
        var who = holder.Describe();
        using var sending = new CancellationTokenSource(_sendBound);

        for (var offset = 0; offset < file.Length; offset += ApproverWire.MaximumAttachmentPartBytes)
        {
            var data = file[offset..Math.Min(file.Length, offset + ApproverWire.MaximumAttachmentPartBytes)];
            var part = new AttachmentPartRequest(file.Length, offset, data) { Vault = request.Vault, Session = request.Session };

            try
            {
                if (offset == 0 && !ApproverProtocol.Fits(part))
                {
                    context.Stderr.WriteLine($"keypaste {verb}: this vault's path is too long to send {who} the file in parts; nothing was sent. Make the change there, or run `keypaste lock` and try again.");
                    return ExitCode.InternalError;
                }

                var reply = await client.AddAttachmentPartAsync(part, sending.Token);

                if (reply is null)
                {
                    // Parts are kept for their edit alone, which was never sent, so nothing can have been saved.
                    context.Stderr.WriteLine(
                        sending.IsCancellationRequested ? $"keypaste {verb}: {who} did not take the file in time; nothing was saved"
                        : offset == 0 ? $"keypaste {verb}: {who} closed the connection at the file's first part, as a version older than this keypaste does; update it. Nothing was sent."
                        : $"keypaste {verb}: {who} closed the connection while the file was being sent; nothing was saved");
                    return ExitCode.InternalError;
                }

                if (!reply.Accepted)
                {
                    context.Stderr.WriteLine($"keypaste {verb}: {EntryNameSanitizer.SanitizeProse(reply.Reason, 1024).Text}");
                    return reply.Refusal is { } kind ? EditLines.ExitOf(kind) : ExitCode.InternalError;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(data);
            }
        }

        return null;
    }
}
