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

    /// <summary>The file was to go and couldn't, such as one a program holds open.</summary>
    NotRemoved = 9,
}

/// <summary>
/// Reads and writes a project folder's <c>.env</c>: each write is made ready in a folder of its own beside the file, which Git never
/// takes, and changes places with the file, so that what came out can be checked and put back. macOS and Linux exchange the two in one
/// step; Windows moves the old one out and then the new one in, so for a moment the file is missing or in use.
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

    /// <summary>The names a file that was replaced can have, by how far the write came.</summary>
    private static readonly string[] _cameOut = [_replaced, _before, _next];

    /// <summary>How long a program that had the file open is given to finish its save.</summary>
    private static readonly TimeSpan _saveTime = TimeSpan.FromSeconds(2);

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
    /// <param name="ready">Called with the name of the folder it is written from once everything is ready, just before the file is replaced; a problem stops the write.</param>
    internal static KeptEnvDiskProblem Replace(string path, byte[]? expected, ReadOnlySpan<byte> next, Func<string, KeptEnvDiskProblem> ready)
    {
        var aside = Aside(path);
        var staged = Path.Combine(aside, _next);
        var before = Path.Combine(aside, _before);
        var contents = next.ToArray();
        var isTaken = false;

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

            if (ready(Path.GetFileName(aside)) is not KeptEnvDiskProblem.None and var problem)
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

            // Not ReplaceFile, which puts the new file over one a program saves in the moment between the two moves.
            File.Move(path, before);

            if (MoveWithoutReplacing(staged, path) is not KeptEnvDiskProblem.None and var taken)
            {
                isTaken = true;
                return taken;
            }

            if (Kept(before, expected))
            {
                return KeptEnvDiskProblem.None;
            }

            // Somebody saved between the last look and the first move: theirs goes back, or what they saved since then stays.
            File.Move(path, staged);
            _ = MoveWithoutReplacing(Holds(staged, contents) ? before : staged, path);
            return KeptEnvDiskProblem.ChangedMeanwhile;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PutBack(before, path);
            return ProblemOf(ex);
        }
        finally
        {
            Clear(aside, file => (isTaken || Path.GetFileName(file) != _before) && Path.GetFileName(file) != _replaced && (Holds(file, expected) || Holds(file, contents) || Path.GetFileName(file) == _part));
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

    /// <summary>Removes the file if it still holds <paramref name="expected"/>. One that is set aside and can't be deleted goes back.</summary>
    /// <param name="path">The file <see cref="Locate"/> found.</param>
    /// <param name="expected">What the file held when it was judged.</param>
    /// <param name="ready">Called once everything is ready, just before the file is set aside; a problem stops the removal.</param>
    /// <param name="delete">Deletes the file at its set-aside path.</param>
    /// <param name="left">Where the file is set aside still, when it could neither go nor come back.</param>
    internal static KeptEnvDiskProblem Remove(string path, byte[] expected, Func<KeptEnvDiskProblem> ready, Action<string> delete, out string? left)
    {
        left = null;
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
                left = File.Exists(before) ? before : null;
                return KeptEnvDiskProblem.ChangedMeanwhile;
            }

            delete(before);
            return KeptEnvDiskProblem.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            PutBack(before, path);
            left = File.Exists(before) ? before : null;
            return ProblemOf(ex) is not KeptEnvDiskProblem.Failed and var problem ? problem : KeptEnvDiskProblem.NotRemoved;
        }
        finally
        {
            Clear(aside, _ => false);
        }
    }

    /// <summary>Puts a file back that was set aside to be removed and never was, unless another is in its place by now.</summary>
    /// <param name="folder">The folder's canonical path.</param>
    /// <param name="name">The file's name.</param>
    /// <param name="copies">The folders beside the file that still hold one that came out of its place.</param>
    /// <returns>Whether the file came back.</returns>
    internal static bool PutBackRemoved(string folder, string name, out IReadOnlyList<string> copies)
    {
        List<string> stay = [];
        copies = stay;
        var cameBack = false;

        try
        {
            var path = Path.Combine(folder, name);

            // While its file is set aside a link leads nowhere, which Locate refuses.
            if (Directory.Exists(folder) && new FileInfo(path) is { LinkTarget: not null } link && link.ResolveLinkTarget(returnFinalTarget: true) is { } target)
            {
                path = Path.Combine(PathIdentity.Canonical(Path.GetDirectoryName(target.FullName)!), target.Name);
            }

            if (!path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, PathIdentity.Comparison) || !Directory.Exists(Path.GetDirectoryName(path)))
            {
                return false;
            }

            foreach (var aside in Directory.GetDirectories(Path.GetDirectoryName(path)!, Path.GetFileName(path) + _mark + "*"))
            {
                var before = Path.Combine(aside, _before);
                var wasAside = File.Exists(before);
                PutBack(before, path);
                cameBack |= wasAside && !File.Exists(before);
                Clear(aside, _ => false);

                if (_cameOut.Any(file => File.Exists(Path.Combine(aside, file))))
                {
                    stay.Add(aside);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next look tries again.
        }

        return cameBack;
    }

    /// <summary>
    /// Settles what earlier writes left beside the file: keypaste's own copies go, the file itself goes back where a write was stopped and
    /// it is missing, and a copy that a program saved to since stays for the person.
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="now">Whether to settle also what a program may still be saving, as when nobody looks again.</param>
    /// <param name="isKeypastes">Whether a copy is one keypaste wrote or replaced, with nobody's edit in it.</param>
    /// <param name="edited">The folders whose copy isn't.</param>
    /// <returns>Whether nothing is left that a program may still be saving.</returns>
    internal static bool ClearLeftovers(string path, bool now, Func<byte[], bool> isKeypastes, out IReadOnlyList<string> edited)
    {
        List<string> stay = [];
        edited = stay;

        try
        {
            var asides = Directory.GetDirectories(Path.GetDirectoryName(path)!, Path.GetFileName(path) + _mark + "*");
            var settled = now ? asides : Array.FindAll(asides, aside => DateTime.UtcNow - Directory.GetLastWriteTimeUtc(aside) > _saveTime);

            foreach (var aside in settled)
            {
                PutBack(Path.Combine(aside, _before), path);

                // One that couldn't go back to its empty place is the only copy.
                var isOnlyCopy = !File.Exists(path);
                Clear(aside, file => Path.GetFileName(file) == _part || !(isOnlyCopy && Path.GetFileName(file) == _before) && (Read(file, out var copy) == KeptEnvDiskProblem.None && copy is not null && isKeypastes(copy)));

                if (_cameOut.Any(file => File.Exists(Path.Combine(aside, file))))
                {
                    stay.Add(aside);
                }
            }

            return settled.Length == asides.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether a write that was stopped had replaced the file, by which of the two lies in its folder; null when that is gone.</summary>
    /// <param name="path">The file.</param>
    /// <param name="aside">The folder's name.</param>
    /// <param name="isNew">Whether bytes are what it was to write.</param>
    internal static bool? WasReplaced(string path, string aside, Func<byte[], bool> isNew)
    {
        var folder = Path.Combine(Path.GetDirectoryName(path)!, aside);
        return File.Exists(Path.Combine(folder, _replaced)) ? true
            : File.Exists(Path.Combine(folder, _before)) ? File.Exists(path) && !File.Exists(Path.Combine(folder, _next))
            : Read(Path.Combine(folder, _next), out var staged) == KeptEnvDiskProblem.None && staged is not null ? !isNew(staged)
            : null;
    }

    /// <summary>Whether a folder of an earlier write is still beside the file.</summary>
    internal static bool IsBeside(string path, string aside) => Directory.Exists(Path.Combine(Path.GetDirectoryName(path)!, aside));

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

    /// <summary>Keeps the file that came out until <see cref="ClearLeftovers"/>, unless somebody saved it before that.</summary>
    private static bool Kept(string file, byte[] expected)
    {
        if (!Holds(file, expected))
        {
            return false;
        }

        File.Move(file, Path.Combine(Path.GetDirectoryName(file)!, _replaced));
        return true;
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
