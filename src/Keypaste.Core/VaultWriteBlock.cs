using System.ComponentModel;
using Keypaste.Core.Internal;

namespace Keypaste.Core;

/// <summary>Why keypaste never writes a vault's file: a mark a person or the system set on it, or an upgrade the person has yet to agree to.</summary>
public enum VaultWriteBlock
{
    /// <summary>The file is marked read-only: no write permission for anyone, or Windows' read-only attribute.</summary>
    File = 1,

    /// <summary>The file is locked: Finder's Locked box, or an immutable flag.</summary>
    Locked = 2,

    /// <summary>The file's folder is marked read-only or locked, so nothing can take the file's place in it.</summary>
    Folder = 3,

    /// <summary>The disk the file is on is mounted read-only.</summary>
    Disk = 4,

    /// <summary>The file was read-only when the vault opened, so its one-time upgrade was made in memory alone and waits for the next unlock.</summary>
    Upgrade = 5,
}

/// <summary>What keeps a vault's file as it is, asked of the file itself.</summary>
public static class VaultWriteBlocks
{
    /// <summary>What marks the file at <paramref name="path"/> read-only now, or null when nothing does; it writes nothing to find out.</summary>
    /// <param name="path">The vault's file, or a link to it.</param>
    /// <returns>The mark, never <see cref="VaultWriteBlock.Upgrade"/>.</returns>
    /// <remarks>
    /// Only marks count. That the system would refuse this person's write is not one: a file someone else owns is still replaced where the
    /// folder allows it, and a network folder can answer that question wrongly, so there the save itself is tried and says why it failed.
    /// </remarks>
    public static VaultWriteBlock? Of(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return ReadOnlyMarks.Of(path);
    }

    /// <summary>The reason as the end of a sentence, naming no path.</summary>
    /// <param name="block">The reason.</param>
    /// <returns>The words, such as "the vault file is read-only".</returns>
    public static string Why(VaultWriteBlock block) => block switch
    {
        VaultWriteBlock.File => "the vault file is read-only",
        VaultWriteBlock.Locked => "the vault file is locked",
        VaultWriteBlock.Folder => "the vault's folder is read-only",
        VaultWriteBlock.Disk => "the disk the vault is on is read-only",
        _ => "this vault still needs its one-time upgrade; lock it and unlock it again to upgrade it",
    };
}

/// <summary>Raised when a vault could not be saved. The file is as it was.</summary>
/// <remarks>Its words name neither a path nor the system's own sentence, which <see cref="Exception.InnerException"/> keeps.</remarks>
public sealed class VaultNotSavedException : VaultException
{
    /// <summary>Creates an exception with no reason.</summary>
    public VaultNotSavedException()
        : this("the system refused it")
    {
    }

    /// <summary>Creates an exception for a reason.</summary>
    /// <param name="why">The reason, as the end of a sentence.</param>
    public VaultNotSavedException(string why)
        : base(Said(why)) => Why = why;

    /// <summary>Creates an exception for a reason and its cause.</summary>
    /// <param name="why">The reason, as the end of a sentence.</param>
    /// <param name="innerException">The underlying failure.</param>
    public VaultNotSavedException(string why, Exception innerException)
        : base(Said(why), innerException) => Why = why;

    /// <summary>Creates an exception for a file keypaste does not write.</summary>
    /// <param name="block">What keeps the file as it is.</param>
    internal VaultNotSavedException(VaultWriteBlock block)
        : this(VaultWriteBlocks.Why(block))
    {
    }

    /// <summary>Why, as the end of a sentence.</summary>
    public string Why { get; }

    private static string Said(string why) => $"Couldn't save: {why}.";

    /// <summary>A file failure in a person's words, as the end of a sentence; one keypaste has no words for keeps its number, which a report can name.</summary>
    internal static string WhyOf(Exception failure) => failure switch
    {
        VaultNotSavedException known => known.Why,
        ObjectDisposedException => "the vault was locked",
        UnreadableVaultFileException => "the vault's file can't be read, so keypaste can't tell whether another program changed it",
        IOException full when KeePassInterop.IsFullDisk(full) => "the disk is full",
        PathTooLongException => "the vault's path is too long for this system; give the file a shorter name or move it to a folder with a shorter path",
        DirectoryNotFoundException or FileNotFoundException => "the vault's folder is no longer there",
        UnauthorizedAccessException => "this account may not write the vault file or its folder",
        Win32Exception native => OfWindows(native.NativeErrorCode),
        IOException io when OperatingSystem.IsWindows() => OfWindows(io.HResult & 0xFFFF),
        IOException { HResult: 30 } => VaultWriteBlocks.Why(VaultWriteBlock.Disk),
        _ => Numbered(failure.HResult),
    };

    private static string OfWindows(int code) => code switch
    {
        5 => "this account may not write the vault file or its folder",
        19 => VaultWriteBlocks.Why(VaultWriteBlock.Disk),
        32 or 33 or 6800 => "another program is using the vault file",
        39 or 112 => "the disk is full",
        _ => Numbered(code),
    };

    private static string Numbered(int code) => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"the system refused it (error {code})");
}
