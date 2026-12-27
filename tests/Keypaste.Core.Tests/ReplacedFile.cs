namespace Keypaste.Core.Tests;

/// <summary>What tells the new file from the one it replaces, besides its bytes.</summary>
public enum Differs
{
    /// <summary>It is another file, moved into place, of the same size and time.</summary>
    InIdentity,

    /// <summary>The same file, written in place and given its old time back.</summary>
    InSize,

    /// <summary>The same file, written in place at another time with as many bytes.</summary>
    InTime,
}

/// <summary>Puts another program's file at a path so that one thing alone tells it from the file that was there.</summary>
internal static class ReplacedFile
{
    /// <summary>Puts the other file there and returns its bytes.</summary>
    internal static byte[] Put(string path, Differs differs)
    {
        var written = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        bytes[^50] ^= 1;

        switch (differs)
        {
            case Differs.InIdentity:
                var beside = path + ".theirs";
                File.WriteAllBytes(beside, bytes);
                File.SetLastWriteTimeUtc(beside, written);
                File.Move(beside, path, overwrite: true);
                break;
            case Differs.InSize:
                bytes = [.. bytes, 0];
                File.WriteAllBytes(path, bytes);
                File.SetLastWriteTimeUtc(path, written);
                break;
            default:
                File.WriteAllBytes(path, bytes);
                File.SetLastWriteTimeUtc(path, written.AddSeconds(2));
                break;
        }

        return bytes;
    }
}
