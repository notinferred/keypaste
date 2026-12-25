using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Keypaste.Core.Projects;

/// <summary>Why a folder's file could not be read, written or removed. Each leaves the file as it was.</summary>
public enum KeptEnvDiskProblem
{
    /// <summary>It could.</summary>
    None = 0,

    /// <summary>The folder isn't there, such as one that was moved or is on a drive not connected.</summary>
    FolderGone = 1,

    /// <summary>The file is a link that leads out of the folder or nowhere.</summary>
    LinkLeavesFolder = 2,

    /// <summary>The file is marked read-only.</summary>
    ReadOnly = 3,

    /// <summary>The system doesn't let keypaste read or write there.</summary>
    Denied = 4,

    /// <summary>The disk is full.</summary>
    Full = 5,

    /// <summary>Another program changed the file at that moment, and its change stayed.</summary>
    ChangedMeanwhile = 6,

    /// <summary>The log line couldn't be written, so the file wasn't either.</summary>
    NotLogged = 7,

    /// <summary>Anything else, such as a program holding the file open; the next try may work.</summary>
    Failed = 8,
}

/// <summary>
/// Reads and writes a project folder's <c>.env</c>: each write goes to a file beside it that only the person can read and replaces it in
/// one step, after a last look that nobody changed it, and is taken back when somebody did in between.
/// </summary>
internal static class KeptEnvDisk
{
    private const int _diskFullUnix = 28;
    private const int _diskFullWindows = unchecked((int)0x80070070);
    private const int _handleDiskFullWindows = unchecked((int)0x80070027);

    private const string _mark = ".keypaste-";
    private const string _stagedEnd = ".tmp";
    private const string _beforeEnd = ".old";

    private static readonly TimeSpan _leftoverAge = TimeSpan.FromMinutes(1);

    /// <summary>Finds the file itself, following a link that stays in the folder.</summary>
    /// <param name="folder">The folder's canonical path.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="path">The file, which need not exist.</param>
    internal static KeptEnvDiskProblem Locate(string folder, string name, out string path)
    {
        path = Path.Combine(folder, name);

        if (!Directory.Exists(folder))
        {
            return KeptEnvDiskProblem.FolderGone;
        }

        try
        {
            if (new FileInfo(path).LinkTarget is null)
            {
                return KeptEnvDiskProblem.None;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return KeptEnvDiskProblem.Denied;
        }

        var target = PathIdentity.Canonical(path);

        if (!File.Exists(target) || !target.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, PathIdentity.Comparison))
        {
            return KeptEnvDiskProblem.LinkLeavesFolder;
        }

        path = target;
        return KeptEnvDiskProblem.None;
    }

    /// <summary>The file's bytes, or null when there is no file.</summary>
    internal static KeptEnvDiskProblem Read(string path, out byte[]? bytes)
    {
        bytes = null;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length > DotEnv.MaximumBytes)
            {
                return KeptEnvDiskProblem.Failed;
            }

            var read = new byte[stream.Length];
            stream.ReadExactly(read);
            bytes = read;
            return KeptEnvDiskProblem.None;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return KeptEnvDiskProblem.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProblemOf(ex);
        }
    }

    /// <summary>Puts <paramref name="next"/> in the file's place, or does nothing.</summary>
    /// <param name="path">The file <see cref="Locate"/> found.</param>
    /// <param name="expected">What the file held when it was judged, or null for no file.</param>
    /// <param name="next">What it holds afterwards.</param>
    /// <param name="log">Called once everything is ready, just before the file is replaced; false stops the write.</param>
    internal static KeptEnvDiskProblem Replace(string path, byte[]? expected, ReadOnlySpan<byte> next, Func<bool> log)
    {
        var staged = Beside(path, _stagedEnd);
        var before = Beside(path, _beforeEnd);

        try
        {
            if (expected is not null && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            {
                return KeptEnvDiskProblem.ReadOnly;
            }

            WriteOwnerOnly(staged, next);

            if (!Holds(path, expected))
            {
                return KeptEnvDiskProblem.ChangedMeanwhile;
            }

            if (!log())
            {
                return KeptEnvDiskProblem.NotLogged;
            }

            if (expected is null)
            {
                return MoveWithoutReplacing(staged, path);
            }

            // ReplaceFile keeps the replaced file's own access list, so it is narrowed before the new values are under it.
            if (OperatingSystem.IsWindows())
            {
                new FileInfo(path).SetAccessControl(OwnerOnly());
            }

            File.Replace(staged, path, before, ignoreMetadataErrors: true);

            if (Holds(before, expected))
            {
                Discard(before);
                return KeptEnvDiskProblem.None;
            }

            // Somebody saved between the last look and the replacement: theirs goes back.
            File.Move(before, path, overwrite: true);
            return KeptEnvDiskProblem.ChangedMeanwhile;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PutBack(before, path);
            return ProblemOf(ex);
        }
        finally
        {
            Discard(staged);
        }
    }

    /// <summary>Removes the file if it still holds <paramref name="expected"/>.</summary>
    internal static KeptEnvDiskProblem Remove(string path, byte[] expected, Func<bool> log)
    {
        var aside = Beside(path, _beforeEnd);

        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            {
                return KeptEnvDiskProblem.ReadOnly;
            }

            if (!Holds(path, expected))
            {
                return KeptEnvDiskProblem.ChangedMeanwhile;
            }

            if (!log())
            {
                return KeptEnvDiskProblem.NotLogged;
            }

            File.Move(path, aside);

            if (!Holds(aside, expected))
            {
                PutBack(aside, path);
                return KeptEnvDiskProblem.ChangedMeanwhile;
            }

            File.Delete(aside);
            return KeptEnvDiskProblem.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProblemOf(ex);
        }
    }

    /// <summary>Removes the copies beside the file that a keypaste which was stopped mid-write left, each holding values.</summary>
    /// <param name="path">The file.</param>
    /// <param name="isKeypastes">Whether a set-aside copy is what keypaste last wrote; one that isn't is somebody's edit, and stays.</param>
    internal static void ClearLeftovers(string path, Func<byte[], bool> isKeypastes)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path) + _mark + "*"))
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > _leftoverAge
                    && (file.EndsWith(_stagedEnd, StringComparison.Ordinal)
                        || (file.EndsWith(_beforeEnd, StringComparison.Ordinal) && Read(file, out var bytes) == KeptEnvDiskProblem.None && bytes is not null && isKeypastes(bytes))))
                {
                    Discard(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next pass looks again.
        }
    }

    /// <summary>Gives a set-aside copy its name back where nothing has taken it, as after a replacement Windows stopped halfway.</summary>
    private static void PutBack(string aside, string path)
    {
        try
        {
            if (File.Exists(aside) && !File.Exists(path))
            {
                File.Move(aside, path, overwrite: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The copy stays beside the file, where the person finds it.
        }
    }

    private static KeptEnvDiskProblem MoveWithoutReplacing(string staged, string path)
    {
        try
        {
            File.Move(staged, path, overwrite: false);
            return KeptEnvDiskProblem.None;
        }
        catch (IOException) when (File.Exists(path))
        {
            return KeptEnvDiskProblem.ChangedMeanwhile;
        }
    }

    // Named after the file, so an ignore rule such as .env.* covers it too.
    private static string Beside(string path, string end) => path + _mark + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)) + end;

    private static bool Holds(string path, byte[]? expected) =>
        Read(path, out var now) == KeptEnvDiskProblem.None
        && (expected is null ? now is null : now is not null && now.AsSpan().SequenceEqual(expected));

    private static void WriteOwnerOnly(string path, ReadOnlySpan<byte> contents)
    {
        using var stream = OperatingSystem.IsWindows()
            ? new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.Read, FileShare.None, bufferSize: 4096, FileOptions.None, OwnerOnly())
            : new FileStream(path, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            });
        stream.Write(contents);
        stream.Flush(flushToDisk: true);
    }

    /// <summary>Full access for the person and for the system itself, which backs files up, and nothing inherited from the folder.</summary>
    [SupportedOSPlatform("windows")]
    private static FileSecurity OwnerOnly()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private static KeptEnvDiskProblem ProblemOf(Exception ex) => ex switch
    {
        UnauthorizedAccessException => KeptEnvDiskProblem.Denied,
        DirectoryNotFoundException => KeptEnvDiskProblem.FolderGone,
        { HResult: _diskFullUnix or _diskFullWindows or _handleDiskFullWindows } => KeptEnvDiskProblem.Full,
        _ => KeptEnvDiskProblem.Failed,
    };

    private static void Discard(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ClearLeftovers takes it at a later pass.
        }
    }
}
