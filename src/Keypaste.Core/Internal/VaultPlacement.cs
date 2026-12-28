namespace Keypaste.Core.Internal;

/// <summary>The bytes one save or restore puts at a vault's path, and what it knows of them there from one attempt to the next.</summary>
/// <remarks>
/// An attempt can fail after its file took the vault's place: another program took it, or keeps it from being read. So every later
/// question, whether the vault changed, whether it is there and whether it was saved, is asked with these bytes in hand.
/// </remarks>
internal sealed class VaultPlacement(string path, byte[] bytes)
{
    /// <summary>How many times the bytes are written again when another program takes the file just put there.</summary>
    internal const int MostTimesWrittenAgain = 2;

    private int _timesTaken;

    /// <summary>The vault's path, or a link there.</summary>
    internal string Path => path;

    /// <summary>The bytes.</summary>
    internal byte[] Bytes => bytes;

    /// <summary>Their SHA-256.</summary>
    internal byte[] Digest { get; } = SHA256.HashData(bytes);

    /// <summary>What the vault's file had apart from its contents, for every file written in its place; null leaves each as it is made.</summary>
    internal KeptProperties? Properties { get; set; }

    /// <summary>Whether a rename or a transaction may have put the bytes at the path, one told as refused included.</summary>
    internal bool WasPut { get; private set; }

    /// <summary>Whether a replacement was told as done, so that whatever is at the path now came after it.</summary>
    internal bool WasThere { get; private set; }

    /// <summary>Whether another program took the file more often than it is written again.</summary>
    internal bool IsTakenEachTime => _timesTaken > MostTimesWrittenAgain;

    /// <summary>Writes the bytes to a new file that <see cref="Put"/> then renames.</summary>
    /// <exception cref="IOException">The file exists or could not be written.</exception>
    internal PendingFile Write(string beside, Action<string>? beforeFlush = null) => PendingFile.Write(beside, bytes, Properties, beforeFlush);

    /// <summary>Renames the written file to the vault's own file.</summary>
    /// <returns>Whether the rename is on disk.</returns>
    /// <exception cref="IOException">The rename was refused.</exception>
    internal bool Put(PendingFile pending, string target, bool overwrite)
    {
        Putting();
        return pending.MoveTo(target, overwrite);
    }

    /// <summary>Notes that the bytes may be at the path from here on.</summary>
    internal void Putting() => WasPut = true;

    /// <summary>Looks for the file just put there, before anything is told as done.</summary>
    /// <param name="target">The vault's file.</param>
    /// <param name="own">The file as it was before its rename. One that differs in anything is read back, so a changed date alone is no other file.</param>
    /// <exception cref="TakenVaultFileException">Another program moved or deleted it already.</exception>
    /// <exception cref="VaultChangedOnDiskException">Another program's version is there.</exception>
    /// <exception cref="UnreadableVaultFileException">A file is there and cannot be read.</exception>
    internal void Look(string target, VaultFiles.Sighting? own)
    {
        WasThere = true;

        if (own is { Number: not 0 } && VaultFiles.Sighting.Of(target) == own)
        {
            return;
        }

        try
        {
            if (!Holds(target))
            {
                throw new VaultChangedOnDiskException();
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _timesTaken++;
            throw new TakenVaultFileException(target, ex);
        }
    }

    /// <summary>Whether the bytes are at the path, whole, once they may have been put there.</summary>
    /// <exception cref="UnreadableVaultFileException">A file is there and cannot be read.</exception>
    internal bool IsThere()
    {
        try
        {
            return WasPut && Holds(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary><see cref="IsThere"/> after a failure, whatever that was: false too for a file that cannot be read.</summary>
    internal bool IsThereAfterAll()
    {
        try
        {
            return IsThere();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool Holds(string file) => CryptographicOperations.FixedTimeEquals(VaultFiles.Digest(file), Digest);
}

/// <summary>Raised when the file just put at the vault's path is gone from it, which another attempt puts there again.</summary>
internal sealed class TakenVaultFileException(string path, Exception innerException) : FileNotFoundException(null, path, innerException);

/// <summary>Raised when a version of the vault arrives after the one there was kept as a copy and before it is replaced, which another attempt keeps too.</summary>
internal sealed class ArrivedVaultFileException : IOException;
