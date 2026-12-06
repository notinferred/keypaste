using System.Collections.Concurrent;
using Keypaste.Core.Editing;
using Keypaste.Core.Ipc;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Holds the parts of a terminal's file for <c>set --attach</c> until its edit arrives on the same connection, at most one
/// file of <see cref="EntryAttachment.MaximumSize"/> per connection, in memory only.
/// </summary>
/// <remarks>
/// A file is joined to the edit that names it only whole and in order; the edit's own check then matches its length and
/// SHA-256. A file no edit takes, a refused part, a part out of order, another unlock's part and a dropped connection each
/// zero and release what was held, so nothing reaches the vault but the bytes a person was asked about.
/// </remarks>
internal sealed class AttachmentStaging
{
    private readonly ConcurrentDictionary<string, StagedFile> _held = new(StringComparer.Ordinal);

    /// <summary>How many connections hold a file's parts.</summary>
    internal int Held => _held.Count;

    /// <summary>Adds one part to the file its connection is sending.</summary>
    /// <param name="connectionId">The connection the part came on.</param>
    /// <param name="session">The unlock it was admitted under.</param>
    /// <param name="part">The part, whose bytes the caller zeroes.</param>
    /// <returns>The reply: how much of the file is held, or why none of it is any more.</returns>
    internal AttachmentPartReply Add(string connectionId, string session, AttachmentPartRequest part)
    {
        if (part.Offset == 0)
        {
            Discard(connectionId);
            _held[connectionId] = new StagedFile(session, new byte[part.Total]);
        }

        if (!_held.TryGetValue(connectionId, out var file)
            || !string.Equals(file.Session, session, StringComparison.Ordinal)
            || file.Bytes.Length != part.Total
            || file.Received != part.Offset
            || (long)part.Offset + part.Data.Length > part.Total)
        {
            Discard(connectionId);
            return new AttachmentPartReply(false, 0, "the file's parts arrived out of order; nothing is held, so send it again") { Refusal = EditRefusalKind.Invalid };
        }

        part.Data.CopyTo(file.Bytes, part.Offset);
        file.Received += part.Data.Length;
        return new AttachmentPartReply(true, file.Received, string.Empty);
    }

    /// <summary>Takes the file a connection sent whole, for the edit that names it; the caller zeroes it once the edit is decided.</summary>
    /// <param name="connectionId">The connection the edit came on.</param>
    /// <param name="session">The unlock the edit was admitted under.</param>
    /// <returns>The file's bytes, or none when the connection sent no whole file under this unlock, which the edit's own check refuses unless it names an empty one.</returns>
    internal byte[] Take(string connectionId, string session)
    {
        if (!_held.TryRemove(connectionId, out var file))
        {
            return [];
        }

        if (string.Equals(file.Session, session, StringComparison.Ordinal) && file.Received == file.Bytes.Length)
        {
            return file.Bytes;
        }

        CryptographicOperations.ZeroMemory(file.Bytes);
        return [];
    }

    /// <summary>Zeroes and releases what a connection holds, as when it ends.</summary>
    /// <param name="connectionId">The connection.</param>
    internal void Discard(string connectionId)
    {
        if (_held.TryRemove(connectionId, out var file))
        {
            CryptographicOperations.ZeroMemory(file.Bytes);
        }
    }

    /// <summary>One file's bytes as they arrive, sized once to the total its first part named so no copy is left behind by growing.</summary>
    private sealed class StagedFile(string session, byte[] bytes)
    {
        internal string Session { get; } = session;

        internal byte[] Bytes { get; } = bytes;

        internal int Received { get; set; }
    }
}
