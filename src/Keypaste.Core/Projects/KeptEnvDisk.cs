using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Keypaste.Core.Internal;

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
/// Reads and writes a project folder's <c>.env</c>: each write is made ready in a folder of its own beside the file, which Git never
/// takes, and changes places with the file in one step, so that what came out can be checked and put back.
/// </summary>
internal static class KeptEnvDisk
{
    private const int _diskFullUnix = 28;
    private const int _diskFullWindows = unchecked((int)0x80070070);
    private const int _handleDiskFullWindows = unchecked((int)0x80070027);

    private const string _mark = ".keypaste-";
    private const string _ignore = ".gitignore";
    private const string _part = "part";
    private const string _next = "next";
    private const string _before = "before";
    private const string _replaced = "replaced";
    private const int _exchanges = 20;

    /// <summary>How long a program that had the file open is given to finish its save.</summary>
    private static readonly TimeSpan _saveTime = TimeSpan.FromSeconds(2);

    private static readonly DateTime _untouched = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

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

    /// <summary>The file's bytes, or null when there is no file. A pipe or a device in its place is refused and never waited for.</summary>
    internal static KeptEnvDiskProblem Read(string path, out byte[]? bytes, long largest = DotEnv.MaximumBytes)
    {
        bytes = null;

        try
        {
            using var stream = Open(path);

            if (stream is null)
            {
                return KeptEnvDiskProblem.None;
            }

            if (stream.Length > largest)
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
    /// <param name="ready">Called once everything is ready, just before the file is replaced; a problem stops the write.</param>
    internal static KeptEnvDiskProblem Replace(string path, byte[]? expected, ReadOnlySpan<byte> next, Func<KeptEnvDiskProblem> ready)
    {
        var aside = Aside(path);
        var staged = Path.Combine(aside, _next);
        var before = Path.Combine(aside, _before);
        var contents = next.ToArray();

        try
        {
            if (expected is not null && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
            {
                return KeptEnvDiskProblem.ReadOnly;
            }

            MakeAside(aside);
            WriteOwnerOnly(Path.Combine(aside, _part), contents);
            File.Move(Path.Combine(aside, _part), staged);

            if (!Holds(path, expected))
            {
                return KeptEnvDiskProblem.ChangedMeanwhile;
            }

            if (ready() is not KeptEnvDiskProblem.None and var problem)
            {
                return problem;
            }

            if (expected is null)
            {
                return MoveWithoutReplacing(staged, path);
            }

            if (!OperatingSystem.IsWindows() && VaultFiles.Exchanged(staged, path))
            {
                return Settle(staged, path, expected, contents);
            }

            // ReplaceFile keeps the replaced file's own access list, so it is narrowed before the new values are under it.
            if (OperatingSystem.IsWindows())
            {
                new FileInfo(path).SetAccessControl(OwnerOnly());
            }

            File.Replace(staged, path, before, ignoreMetadataErrors: true);

            if (Kept(before, expected))
            {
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
            Clear(aside, file => Path.GetFileName(file) is not (_before or _replaced) && (Holds(file, expected) || Holds(file, contents) || Path.GetFileName(file) == _part));
        }
    }

    /// <summary>
    /// Checks what came out of the file's place, and puts back what somebody saved there in between. Each exchange may bring out a save
    /// newer still, which goes back in turn, until what comes out is what keypaste put there last.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    private static KeptEnvDiskProblem Settle(string staged, string path, byte[] expected, byte[] contents)
    {
        if (Kept(staged, expected))
        {
            return KeptEnvDiskProblem.None;
        }

        var put = contents;

        for (var i = 0; i < _exchanges && Read(staged, out var theirs) == KeptEnvDiskProblem.None && theirs is not null; i++)
        {
            try
            {
                if (!VaultFiles.Exchanged(staged, path))
                {
                    break;
                }
            }
            catch (FileNotFoundException)
            {
                PutBack(staged, path);
                break;
            }

            if (Holds(staged, put))
            {
                File.Delete(staged);
                break;
            }

            put = theirs;
        }

        return KeptEnvDiskProblem.ChangedMeanwhile;
    }

    /// <summary>Removes the file if it still holds <paramref name="expected"/>.</summary>
    internal static KeptEnvDiskProblem Remove(string path, byte[] expected, Func<KeptEnvDiskProblem> ready)
    {
        var aside = Aside(path);
        var before = Path.Combine(aside, _before);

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

            MakeAside(aside);

            if (ready() is not KeptEnvDiskProblem.None and var problem)
            {
                return problem;
            }

            File.Move(path, before);

            if (!Holds(before, expected))
            {
                PutBack(before, path);
                return KeptEnvDiskProblem.ChangedMeanwhile;
            }

            File.Delete(before);
            return KeptEnvDiskProblem.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ProblemOf(ex);
        }
        finally
        {
            Clear(aside, _ => false);
        }
    }

    /// <summary>
    /// Settles what earlier writes left beside the file. What the last one replaced goes back where a program that had it open saved it
    /// since; the file itself goes back where a write was stopped and it is missing; and copies of keypaste's go.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="now">Whether to settle also what a program may still be saving, as when nobody looks again.</param>
    /// <param name="isWritten">Whether bytes are what keypaste last wrote.</param>
    /// <param name="isKeypastes">Whether a copy is one keypaste wrote or replaced; one that doesn't is somebody's edit, and stays.</param>
    /// <param name="wentBack">Whether somebody's save went back in the file's place.</param>
    /// <returns>Whether all of it was settled.</returns>
    internal static bool ClearLeftovers(string path, bool now, Func<byte[], bool> isWritten, Func<byte[], bool> isKeypastes, out bool wentBack)
    {
        wentBack = false;

        try
        {
            var asides = Directory.GetDirectories(Path.GetDirectoryName(path)!, Path.GetFileName(path) + _mark + "*").OrderByDescending(Directory.GetLastWriteTimeUtc).ToList();
            var settled = now ? asides : asides.FindAll(aside => DateTime.UtcNow - Directory.GetLastWriteTimeUtc(aside) > _saveTime);

            foreach (var aside in settled)
            {
                var replaced = Path.Combine(aside, _replaced);

                if (aside == asides[0] && File.Exists(replaced) && !IsUntouched(replaced) && Read(path, out var bytes) == KeptEnvDiskProblem.None && bytes is not null && isWritten(bytes))
                {
                    File.Move(replaced, path, overwrite: true);
                    wentBack = true;
                }

                PutBack(Path.Combine(aside, _before), path);
                Clear(aside, file => Path.GetFileName(file) == _part || IsUntouched(file) || (Read(file, out var copy) == KeptEnvDiskProblem.None && copy is not null && isKeypastes(copy)));
            }

            return settled.Count == asides.Count;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        static bool IsUntouched(string file) => File.GetLastWriteTimeUtc(file) == _untouched;
    }

    /// <summary>Gives a set-aside file its name back where nothing has taken it, as after a replacement Windows stopped halfway.</summary>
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

    private static FileStream? Open(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        return UnixFileFacts.TryOpenRegular(path, out var stream, out var missing, out var problem) ? stream
            : missing ? null
            : File.Exists(path) && new FileInfo(path).UnixFileMode.HasFlag(UnixFileMode.UserRead) ? throw new IOException(problem)
            : throw new UnauthorizedAccessException(problem);
    }

    private static string Aside(string path) => path + _mark + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>Makes the folder a write is prepared in, which tells Git to take nothing in it, whatever the project's own rules cover.</summary>
    private static void MakeAside(string aside)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(aside);
        }
        else
        {
            Directory.CreateDirectory(aside, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        File.WriteAllText(Path.Combine(aside, _ignore), "*\n");
    }

    /// <summary>Removes the files in a folder of <see cref="MakeAside"/>'s that may go, and the folder once nothing else is in it.</summary>
    private static void Clear(string aside, Func<string, bool> mayGo)
    {
        try
        {
            if (!Directory.Exists(aside))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(aside).Where(file => Path.GetFileName(file) != _ignore && mayGo(file)).ToList())
            {
                File.Delete(file);
            }

            if (Directory.EnumerateFileSystemEntries(aside).All(file => Path.GetFileName(file) == _ignore))
            {
                Directory.Delete(aside, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ClearLeftovers takes it at a later pass.
        }
    }

    /// <summary>
    /// Keeps the file that came out until <see cref="ClearLeftovers"/>, with a time of its own, so that a save by a program that still has
    /// it open shows; false where somebody saved it before that.
    /// </summary>
    private static bool Kept(string file, byte[] expected)
    {
        File.SetLastWriteTimeUtc(file, _untouched);

        if (Holds(file, expected))
        {
            File.Move(file, Path.Combine(Path.GetDirectoryName(file)!, _replaced));
            return true;
        }

        File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
        return false;
    }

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
}
