using Keypaste.Core.Ipc;
using Keypaste.Core.Requests;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Holds the parts of the one terminal's file for <c>set --attach</c> that this app takes at a time, until its edit arrives on
/// the same connection, in memory only and never more than <see cref="EntryAttachment.MaximumSize"/>.
/// </summary>
/// <remarks>
/// <para>
/// One file at a time across every vault the app has open, so a same-user program holds at most one file's worth of the app's
/// memory however many connections it opens; a second connection's file is refused while the first is in progress. The buffer
/// grows as parts arrive, never from the total a first part declares.
/// </para>
/// <para>
/// A file is joined to the edit that names it only whole, in order and from its own connection; the edit's own check then
/// matches its length and SHA-256. A file no edit takes, a refused part, a part out of order, another unlock's part and a
/// dropped connection each zero and release what was held, so nothing reaches the vault but the bytes a person was asked about.
/// </para>
/// </remarks>
public sealed class AttachmentStaging
{
    /// <summary>What a terminal is told while another terminal's file is being sent.</summary>
    internal const string Busy = "another file is being sent to the keypaste app; try again once it is done";

    /// <summary>How long a file may receive nothing before another terminal's first part may take its place.</summary>
    internal static readonly TimeSpan Stalled = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly TimeProvider _clock;
    private StagedFile? _held;

    /// <summary>A staging on the system's clock.</summary>
    public AttachmentStaging()
        : this(TimeProvider.System)
    {
    }

    /// <summary>A staging whose stalled files are judged by <paramref name="clock"/>.</summary>
    /// <param name="clock">The time a part arrives.</param>
    internal AttachmentStaging(TimeProvider clock)
    {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>How many files are held: zero or one.</summary>
    internal int Held
    {
        get
        {
            lock (_lock)
            {
                return _held is null ? 0 : 1;
            }
        }
    }

    /// <summary>Adds one part to the file its connection is sending.</summary>
    /// <param name="connectionId">The connection the part came on.</param>
    /// <param name="session">The unlock it was admitted under.</param>
    /// <param name="part">The part, whose bytes the caller zeroes.</param>
    /// <returns>The reply: how much of the file is held, or why none of it is any more.</returns>
    internal AttachmentPartReply Add(string connectionId, string session, AttachmentPartRequest part)
    {
        lock (_lock)
        {
            var now = _clock.GetUtcNow();

            // A file that stopped arriving gives way to a new one, so a connection left open can't hold the slot for good.
            if (_held is { } other && !string.Equals(other.Connection, connectionId, StringComparison.Ordinal))
            {
                if (part.Offset != 0 || now - other.LastPart < Stalled)
                {
                    return new AttachmentPartReply(false, 0, Busy) { Refusal = EditRefusalKind.Conflict };
                }

                Release();
            }

            if (part.Offset == 0)
            {
                Release();
                _held = new StagedFile(connectionId, session, part.Total, now);
            }

            if (_held is not { } file
                || !string.Equals(file.Session, session, StringComparison.Ordinal)
                || file.Total != part.Total
                || file.Received != part.Offset
                || (long)part.Offset + part.Data.Length > part.Total)
            {
                Release();
                return new AttachmentPartReply(false, 0, "the file's parts arrived out of order; nothing is held, so send it again") { Refusal = EditRefusalKind.Invalid };
            }

            file.Append(part.Data, now);
            return new AttachmentPartReply(true, file.Received, string.Empty);
        }
    }

    /// <summary>Takes the file a connection sent whole, for the edit that names it; the caller zeroes it once the edit is decided.</summary>
    /// <param name="connectionId">The connection the edit came on.</param>
    /// <param name="session">The unlock the edit was admitted under.</param>
    /// <returns>The file's bytes, or none when this connection sent no whole file under this unlock, which the edit's own check refuses unless it names an empty one.</returns>
    internal byte[] Take(string connectionId, string session)
    {
        lock (_lock)
        {
            if (_held is not { } file || !string.Equals(file.Connection, connectionId, StringComparison.Ordinal))
            {
                return [];
            }

            _held = null;

            if (string.Equals(file.Session, session, StringComparison.Ordinal) && file.Received == file.Total)
            {
                return file.Whole();
            }

            file.Zero();
            return [];
        }
    }

    /// <summary>Zeroes and releases what a connection holds, as when it ends; another connection's file is left as it is.</summary>
    /// <param name="connectionId">The connection.</param>
    internal void Discard(string connectionId)
    {
        lock (_lock)
        {
            if (_held is { } file && string.Equals(file.Connection, connectionId, StringComparison.Ordinal))
            {
                Release();
            }
        }
    }

    private void Release()
    {
        _held?.Zero();
        _held = null;
    }

    /// <summary>One file's bytes as they arrive, its buffer grown by doubling, each outgrown buffer zeroed before it is let go.</summary>
    private sealed class StagedFile(string connection, string session, int total, DateTimeOffset started)
    {
        private byte[] _bytes = [];

        internal string Connection { get; } = connection;

        internal string Session { get; } = session;

        internal int Total { get; } = total;

        internal int Received { get; private set; }

        /// <summary>When its last part arrived, or it was started.</summary>
        internal DateTimeOffset LastPart { get; private set; } = started;

        internal void Append(ReadOnlySpan<byte> data, DateTimeOffset at)
        {
            LastPart = at;

            if (Received + data.Length > _bytes.Length)
            {
                var grown = new byte[Math.Min(Total, Math.Max(Received + data.Length, _bytes.Length * 2))];
                _bytes.AsSpan(0, Received).CopyTo(grown);
                CryptographicOperations.ZeroMemory(_bytes);
                _bytes = grown;
            }

            data.CopyTo(_bytes.AsSpan(Received));
            Received += data.Length;
        }

        /// <summary>The whole file, exactly its length; any spare buffer is zeroed.</summary>
        internal byte[] Whole()
        {
            if (_bytes.Length == Received)
            {
                return _bytes;
            }

            var exact = _bytes[..Received];
            CryptographicOperations.ZeroMemory(_bytes);
            return exact;
        }

        internal void Zero() => CryptographicOperations.ZeroMemory(_bytes);
    }
}
