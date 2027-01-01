using Keypaste.Core.Internal;
using Keypaste.Core.Ownership;

namespace Keypaste.Core;

/// <summary>
/// Facts about the KDBX container format, and the key-derivation parameters keypaste writes.
/// </summary>
/// <remarks>
/// <para>
/// The Argon2 values here are stated explicitly rather than inherited from the underlying
/// library's defaults. They happen to agree with KeePass 2.61 today; pinning them means that
/// if an upstream default ever changes, it surfaces as a failing test (<c>KeyDerivationCostTests</c>)
/// rather than as a silent change to how every vault keypaste writes is protected.
/// </para>
/// <para>
/// keypaste implements no cryptography (docs/security-model.md law 6). These are configuration, not
/// algorithms.
/// </para>
/// </remarks>
public static class KdbxFormat
{
    /// <summary>First four bytes of any KDBX file, as a little-endian 32-bit value.</summary>
    public const uint FileSignature1 = 0x9AA2D903;

    /// <summary>Bytes four through seven of a KDBX 2+ file, as a little-endian 32-bit value.</summary>
    public const uint FileSignature2 = 0xB54BFB67;

    /// <summary>Number of Argon2 passes over memory.</summary>
    public const ulong Argon2Iterations = 2;

    /// <summary>Argon2 memory cost, in bytes (64 MiB).</summary>
    public const ulong Argon2Memory = 64UL * 1024 * 1024;

    /// <summary>Number of Argon2 lanes.</summary>
    public const uint Argon2Parallelism = 2;

    /// <summary>Argon2 algorithm version, 0x13 (1.3).</summary>
    public const uint Argon2Version = 0x13;
}

/// <summary>
/// The unencrypted prefix of a KDBX file: its signature and format version.
/// </summary>
/// <remarks>
/// Reading this requires no key, because these twelve bytes precede everything the master
/// password protects. It exists so that keypaste can assert what it actually wrote to disk —
/// a KDBX 3.1 file and a KDBX 4.x file are both "a working vault" to a caller, but only one
/// of them can carry Argon2, so a silent downgrade is a security regression that no
/// round-trip test would otherwise notice.
/// </remarks>
public readonly record struct KdbxHeader
{
    /// <summary>Major format version. 4 for KDBX4.</summary>
    public required ushort FormatMajorVersion { get; init; }

    /// <summary>Minor format version.</summary>
    public required ushort FormatMinorVersion { get; init; }

    /// <summary>
    /// Reads the format signature and version from a KDBX file without decrypting it.
    /// </summary>
    /// <param name="path">Path of the file to inspect.</param>
    /// <returns>The file's format version.</returns>
    /// <exception cref="VaultException">
    /// The file is shorter than a KDBX header, or does not carry the KDBX signature.
    /// </exception>
    public static KdbxHeader Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        Span<byte> prefix = stackalloc byte[12];
        using (FileStream stream = VaultFiles.OpenRead(path))
        {
            if (stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false) < prefix.Length)
            {
                throw new VaultException($"'{path}' is too short to be a KeePass database.");
            }
        }

        return Of(prefix) ?? throw new VaultException(
            $"'{path}' is not a KeePass database (signature {BinaryPrimitives.ReadUInt32LittleEndian(prefix[..4]):X8} {BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..8]):X8}).");
    }

    /// <summary>The header at the start of a file's bytes, read without decrypting anything.</summary>
    /// <param name="bytes">The file's bytes, or at least their first twelve.</param>
    /// <returns>The format version, or null when the bytes are shorter than a header or carry no KDBX signature.</returns>
    internal static KdbxHeader? Of(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 12
        && BinaryPrimitives.ReadUInt32LittleEndian(bytes[..4]) == KdbxFormat.FileSignature1
        && BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..8]) == KdbxFormat.FileSignature2
            ? new KdbxHeader
            {
                FormatMinorVersion = BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..10]),
                FormatMajorVersion = BinaryPrimitives.ReadUInt16LittleEndian(bytes[10..12]),
            }
            : null;

    /// <summary>Whether the file at <paramref name="path"/> is a KDBX file saved in a format older than 4.1.</summary>
    /// <param name="path">Path of the file to inspect.</param>
    /// <returns><see langword="false"/> for a file at 4.1 or later, or one whose first twelve bytes cannot be read as a header.</returns>
    public static bool IsOlderThan41(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        Span<byte> start = stackalloc byte[12];

        try
        {
            using var file = VaultFiles.OpenRead(path);
            file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return Of(start) is { } header && (header.FormatMajorVersion < 4 || (header.FormatMajorVersion == 4 && header.FormatMinorVersion == 0));
    }

    /// <summary>Whether the file at <paramref name="path"/> can be read and holds a whole KDBX 4 vault, as far as shows without its key.</summary>
    /// <param name="path">Path of the file to inspect.</param>
    /// <returns><see langword="true"/> when its header is the one its stored hash was made of and its blocks reach exactly to its end.</returns>
    /// <remarks>
    /// Damage inside a block's data doesn't show, since only the vault's key can check it. A file in an older format says nothing of
    /// its end, so it never counts as whole.
    /// </remarks>
    internal static bool IsWhole(string path)
    {
        try
        {
            using var file = VaultFiles.OpenRegular(path);
            return ShapeOf(RandomAccess.GetLength(file), (at, count) => VaultFiles.ReadAt(file, at, count)) is Shape.Whole;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Whether a file's bytes show without its key that they are no whole vault: too few, no KeePass file's, cut short, or a header its own hash denies.</summary>
    /// <param name="bytes">The whole file.</param>
    /// <returns><see langword="false"/> for all that isn't shown, as of a KeePass 1 file or a KDBX version after 4.1, whose shape this can't judge.</returns>
    internal static bool IsShownDamaged(byte[] bytes) =>
        bytes.Length < 12
        // Every KeePass file there has been starts with these four, whatever follows them.
        || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != KdbxFormat.FileSignature1
        || (Of(bytes) is { FormatMajorVersion: 4, FormatMinorVersion: <= 1 } && ShapeOf(bytes.Length, (at, count) => bytes.AsSpan((int)at, count).ToArray()) is Shape.Damaged);

    /// <summary>What a KDBX 4 file's header and blocks say of it without its key.</summary>
    private enum Shape
    {
        /// <summary>Nothing: it is another version, larger than is looked through, or goes on after its end.</summary>
        Unknown,

        /// <summary>Its header is the one its stored hash was made of and its blocks reach exactly to its end.</summary>
        Whole,

        /// <summary>It ends before its header or blocks do, or its header is not the one its stored hash was made of.</summary>
        Damaged,
    }

    /// <param name="length">The file's length.</param>
    /// <param name="read">Reads as many bytes from a place, all of them in the file.</param>
    private static Shape ShapeOf(long length, Func<long, int, byte[]> read)
    {
        const int Hash = 32;
        const int MostHeader = 16 * 1024 * 1024;
        const int MostFields = 1000;
        const int MostBlocks = 64 * 1024;

        long at = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        if (Next(12) is not { } start || Of(start) is not { FormatMajorVersion: 4 })
        {
            return Shape.Unknown;
        }

        hash.AppendData(start);

        // Each field is one byte of what it is and four of its length, then its data; the field of type 0 ends the header.
        byte[]? field;
        var fields = 0;

        do
        {
            field = Next(5);

            if (field is null)
            {
                return Shape.Damaged;
            }

            hash.AppendData(field);
            var size = BinaryPrimitives.ReadInt32LittleEndian(field.AsSpan(1));

            if (size >= 0 && at + size <= length && (at + size > MostHeader || ++fields > MostFields))
            {
                return Shape.Unknown;
            }

            if (Next(size) is not { } data)
            {
                return Shape.Damaged;
            }

            hash.AppendData(data);
        }
        while (field[0] != 0);

        if (Next(Hash) is not { } stored || !stored.AsSpan().SequenceEqual(hash.GetHashAndReset()))
        {
            return Shape.Damaged;
        }

        // The header's HMAC, then blocks of an HMAC, a length and as many bytes, the last of length zero.
        at += Hash;

        for (var block = 0; block < MostBlocks; block++)
        {
            at += Hash;

            if (Next(4) is not { } sized)
            {
                return Shape.Damaged;
            }

            var size = BinaryPrimitives.ReadInt32LittleEndian(sized);

            if (size == 0)
            {
                return at == length ? Shape.Whole : Shape.Unknown;
            }

            if (size < 0 || at + size > length)
            {
                return Shape.Damaged;
            }

            at += size;
        }

        return Shape.Unknown;

        byte[]? Next(int count)
        {
            if (count < 0 || at + count > length)
            {
                return null;
            }

            var bytes = read(at, count);
            at += count;
            return bytes;
        }
    }

    /// <summary>Whether the file at <paramref name="path"/> carries the KDBX signature.</summary>
    /// <param name="path">Path of the file to inspect.</param>
    /// <returns><see langword="true"/> when the first twelve bytes are a KDBX header.</returns>
    /// <remarks>
    /// The question <see cref="Read"/> answers, asked by a caller that has somewhere to go when the
    /// answer is no. A file that cannot be read at all answers <see langword="false"/>: whoever
    /// could not open it is about to fail on it anyway, with a better message than a guess. Neither does
    /// it open what has no length, since a FIFO or a device could hold the caller's thread for good.
    /// </remarks>
    public static bool IsVaultFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (!HandedFile.IsWholeFile(path))
        {
            return false;
        }

        try
        {
            _ = Read(path);
            return true;
        }
        catch (Exception ex) when (ex is VaultException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
