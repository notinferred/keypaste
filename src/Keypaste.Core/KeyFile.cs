namespace Keypaste.Core;

/// <summary>Reads a file a person chose to put a key or a certificate from it in the vault. Its path and name are kept nowhere.</summary>
public static class KeyFile
{
    /// <summary>The most a file may hold: far above any key or chain of certificates.</summary>
    public const int MaximumSize = 256 * 1024;

    /// <summary>Reads the whole file.</summary>
    /// <param name="path">The file the person chose.</param>
    /// <param name="failure">Why it was not read, for the person; empty when it was.</param>
    /// <returns>What it holds, which the caller wipes; null when it was not read.</returns>
    public static byte[]? Read(string path, out string failure)
    {
        ArgumentNullException.ThrowIfNull(path);
        failure = string.Empty;

        // Before it is opened, since opening a pipe or a device could wait forever.
        if (Ownership.HandedFile.LengthOf(path) is not (> 0 and var length))
        {
            failure = "There is nothing in that file keypaste can read.";
            return null;
        }

        if (length > MaximumSize)
        {
            failure = "That file is too large to be a key or a certificate.";
            return null;
        }

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var held = new byte[length];
            file.ReadExactly(held);
            return held;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure = "keypaste couldn't read that file. Check that you can open it, then choose it again.";
            return null;
        }
    }
}
