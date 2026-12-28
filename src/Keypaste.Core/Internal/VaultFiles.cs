using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Internal;

/// <summary>Every write, copy, rename and removal of a vault file, its exports and its backups, each on the disk when it returns.</summary>
/// <remarks>
/// Two exceptions: the file a save or restore renames onto the vault is <see cref="PendingFile"/>'s, and a Windows transaction is made
/// by KeePassLib inside <c>KeePassInterop.Replace</c>, the only file that may reach KeePassLib. <c>VaultFilesSourceRulesTests</c> holds the rules.
/// </remarks>
internal static class VaultFiles
{
    private const uint _moveReplaceExisting = 0x1;
    private const uint _moveWriteThrough = 0x8;
    private const int _fullFsync = 51;
    private const uint _renameExclusive = 0x4;
    private const uint _renameNoReplace = 0x1;
    private const uint _renameSwap = 0x2;
    private const uint _renameExchange = 0x2;
    private const int _atCurrentDirectory = -100;
    private const int _invalidArgument = 22;
    private const uint _deviceAttribute = 0x2;
    private const uint _numberAttribute = 0x2000000;
    private const nuint _noFollow = 1;
    private const int _reads = 3;
    private const int _nonBlockingMac = 0x4 | 0x1000000;
    private const int _nonBlockingLinux = 0x800 | 0x80000;
    private const int _windowsShortPath = 260;
    private const int _windowsLongestName = 255;
    private const int _windowsInvalidName = 123;
    private const int _windowsInvalidParameter = 87;

    /// <summary>Opens a vault file to read, beside any writer, including a save whose rename still holds the vault's name.</summary>
    /// <remarks>
    /// On Windows a rename keeps a handle with delete access on the file it moved, and a write-through rename keeps it while it
    /// flushes, so a reader that does not share delete is refused at the name for that moment. A torn read cannot pass for a
    /// vault, since KeePass's format checks its own integrity, and a change check compares the whole file's digest.
    /// </remarks>
    /// <exception cref="IOException">The file could not be opened.</exception>
    internal static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary><see cref="OpenRead"/> for a path another program may have put anything at: a FIFO or a device, whose open or read could wait forever, is refused.</summary>
    /// <exception cref="IOException">The file could not be opened, or is no file with bytes in it.</exception>
    internal static SafeFileHandle OpenRegular(string path)
    {
        SafeFileHandle opened;

        if (OperatingSystem.IsWindows())
        {
            opened = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        else
        {
            // .NET opens without O_NONBLOCK, which is what keeps a FIFO with no writer from holding this thread.
            var descriptor = Open(System.Text.Encoding.UTF8.GetBytes(path + '\0'), OperatingSystem.IsMacOS() ? _nonBlockingMac : _nonBlockingLinux);

            if (descriptor < 0)
            {
                throw new IOException($"'{path}' could not be opened.", Marshal.GetLastPInvokeError());
            }

            opened = new SafeFileHandle(descriptor, ownsHandle: true);
        }

        try
        {
            if (opened.Type == FileHandleType.RegularFile && RandomAccess.GetLength(opened) > 0)
            {
                return opened;
            }
        }
        catch (NotSupportedException)
        {
        }

        opened.Dispose();
        throw new IOException($"'{path}' is not a file with bytes in it.");
    }

    /// <summary>Reads exactly <paramref name="count"/> bytes at a position of a file <see cref="OpenRegular"/> opened.</summary>
    /// <exception cref="IOException">The file could not be read, or ends before them.</exception>
    internal static byte[] ReadAt(SafeFileHandle file, long position, int count)
    {
        var bytes = new byte[count];

        for (var read = 0; read < count;)
        {
            // .NET reads a handle opened with O_NONBLOCK as a pipe, from where it last stood and not from a position.
            var got = OperatingSystem.IsWindows()
                ? RandomAccess.Read(file, bytes.AsSpan(read), position + read)
                : (int)ReadAtPosition(file, ref bytes[read], (nuint)(count - read), position + read);

            read += got switch
            {
                > 0 => got,
                0 => throw new EndOfStreamException(),
                _ => throw new IOException("The file could not be read.", Marshal.GetLastPInvokeError()),
            };
        }

        return bytes;
    }

    /// <summary>Reads a whole vault file as <see cref="OpenRead"/> opens it.</summary>
    /// <exception cref="IOException">The file could not be read.</exception>
    internal static byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
        using var bytes = new MemoryStream(stream.CanSeek ? (int)Math.Min(stream.Length, int.MaxValue) : 0);
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>Whether a file still holds what keypaste last read or wrote there, asked just before a rename replaces it.</summary>
    /// <param name="path">The file, or a link to it.</param>
    /// <param name="digest">The SHA-256 of what it held.</param>
    /// <param name="beforeLastLook">Called after the file is read and before it is looked at again; a throw ends the question.</param>
    /// <remarks>
    /// Reading takes long enough for another program to put a new file at the path, which a reader of the old one never sees. So the
    /// file's identity, size and last-write time are taken before it is read and once more at the end, and it is read again if any of
    /// them moved. The reads are bounded, and a file that still moved at the last one counts as another.
    /// </remarks>
    /// <exception cref="FileNotFoundException">No file is there.</exception>
    /// <exception cref="DirectoryNotFoundException">Its folder is not there.</exception>
    /// <exception cref="UnreadableVaultFileException">The file is there and cannot be read, which says nothing of what it holds.</exception>
    internal static bool StillHolds(string path, ReadOnlySpan<byte> digest, Action? beforeLastLook = null) => StillHolds(path, digest, beforeLastLook, Sighting.Of);

    /// <summary><see cref="StillHolds(string, ReadOnlySpan{byte}, Action?)"/> with the look given, so a test can stand in for a file system.</summary>
    internal static bool StillHolds(string path, ReadOnlySpan<byte> digest, Action? beforeLastLook, Func<string, Sighting?> look)
    {
        for (var read = 1; ; read++)
        {
            var before = look(path);

            if (!CryptographicOperations.FixedTimeEquals(Digest(path), digest))
            {
                return false;
            }

            beforeLastLook?.Invoke();

            var after = look(path);

            if (after == before)
            {
                return true;
            }

            if (after is null)
            {
                throw new FileNotFoundException(null, path);
            }

            if (read == _reads)
            {
                // No more reads. Two looks in a row that number the file differently are a file system that never answers the same twice,
                // whose files only their size and time tell apart; anywhere else another number is another file.
                return look(path) is { } again
                    && (again.Device, again.Number) != (after.Value.Device, after.Value.Number)
                    && (before?.Length, before?.WrittenAt) == (after.Value.Length, after.Value.WrittenAt)
                    && (again.Length, again.WrittenAt) == (after.Value.Length, after.Value.WrittenAt);
            }
        }
    }

    /// <summary>The SHA-256 of the file at a path.</summary>
    /// <exception cref="FileNotFoundException">No file is there.</exception>
    /// <exception cref="DirectoryNotFoundException">Its folder is not there.</exception>
    /// <exception cref="UnreadableVaultFileException">The file is there and cannot be read.</exception>
    internal static byte[] Digest(string path)
    {
        try
        {
            using var stream = OpenRead(path);
            return SHA256.HashData(stream);
        }
        catch (Exception ex) when (ex is not (FileNotFoundException or DirectoryNotFoundException) && ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new UnreadableVaultFileException(ex);
        }
    }

    /// <summary>Whether no file is at a path though its folder is there; false too when the system would not say.</summary>
    internal static bool IsGone(string path)
    {
        try
        {
            var target = WriteTarget(Path.GetFullPath(path));

            try
            {
                _ = File.GetAttributes(target);
                return false;
            }
            catch (FileNotFoundException)
            {
                return Directory.Exists(Path.GetDirectoryName(target));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>What tells the file at a path from another put in its place, without reading it.</summary>
    /// <param name="Device">The volume it is on, or 0 where the system does not say.</param>
    /// <param name="Number">Its number on that volume, or 0 where the system does not say, which leaves the size and time to decide.</param>
    /// <param name="Length">Its size.</param>
    /// <param name="WrittenAt">When it was last written.</param>
    internal readonly record struct Sighting(ulong Device, ulong Number, long Length, DateTime WrittenAt)
    {
        /// <summary>Whether the system identifies this as the same file, whatever was written to it between looks.</summary>
        internal bool IsSameFile((ulong Device, ulong Number) other) => Number != 0 && (Device, Number) == other;

        /// <summary>Whether the name itself still belongs to this file, without following a link put there instead.</summary>
        internal bool IsAt(string path) => IsSameFile(IdentityOf(path));

        /// <summary>The file as written, unless its name changed hands while it was being written.</summary>
        internal Sighting? AfterWriting(string path) =>
            Of(path) is { } written && (IsSameFile((written.Device, written.Number)) || (Number, written.Number) == (0, 0)) ? written : null;

        /// <summary>The file at a path, through a link, or null when none can be seen there.</summary>
        internal static Sighting? Of(string path)
        {
            try
            {
                var target = WriteTarget(path);
                var file = new FileInfo(target);

                if (!file.Exists)
                {
                    return null;
                }

                var (device, number) = IdentityOf(target);
                return new Sighting(device, number, file.Length, file.LastWriteTimeUtc);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                return null;
            }
        }
    }

    private static (ulong Device, ulong Number) IdentityOf(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            return Projects.FolderIdentity.OnLinux(path) is { } on ? (on.Device, on.Number) : default;
        }

        if (OperatingSystem.IsMacOS())
        {
            // The answer is its length, the device and then the number in two halves.
            var asked = new AttributeList { Count = 5, Common = _deviceAttribute | _numberAttribute };
            var answer = new uint[4];
            return GetAttributeList(System.Text.Encoding.UTF8.GetBytes(path + '\0'), ref asked, answer, sizeof(uint) * 4, _noFollow) == 0 && answer[0] == sizeof(uint) * 4
                ? (answer[1], answer[2] | ((ulong)answer[3] << 32))
                : default;
        }

        if (OperatingSystem.IsWindows())
        {
            // Asked for no access, so no other handle can refuse it.
            using var file = PendingFile.Seen(path);
            return IdentityOf(file);
        }

        return default;
    }

    /// <summary>The volume and file number of the open file, or zeroes when Windows cannot identify it.</summary>
    [SupportedOSPlatform("windows")]
    internal static (ulong Device, ulong Number) IdentityOf(SafeFileHandle file)
    {
        // BY_HANDLE_FILE_INFORMATION holds the volume's serial number at 28 bytes and the file's number in the last eight, its high half first.
        var answer = new uint[13];
        return !file.IsInvalid && GetFileInformationByHandle(file, answer) ? (answer[7], ((ulong)answer[11] << 32) | answer[12]) : default;
    }

    /// <summary>Copies <paramref name="source"/> to a new owner-only file at <paramref name="destination"/>, flushed to disk.</summary>
    /// <returns>The file created, when it can be identified.</returns>
    /// <exception cref="IOException">The destination exists, or either file could not be used.</exception>
    internal static Sighting? Copy(string source, string destination)
    {
        // Shares as File.Copy did, so a vault another program holds open can still be backed up.
        using var from = OpenRead(source);
        return WriteAndFlush(destination, to => from.CopyTo(to));
    }

    /// <summary>Writes <paramref name="bytes"/> to a new owner-only file, flushed to disk.</summary>
    /// <param name="destination">The file to create.</param>
    /// <param name="bytes">Its contents.</param>
    /// <param name="beforeFlush">Called with <paramref name="destination"/> after the bytes and before the flush, so a test can fail the write as a full disk does.</param>
    /// <param name="properties">What the file is given before the flush; null to leave it as made.</param>
    /// <returns>The file as written, when it can be identified.</returns>
    /// <exception cref="IOException">The file exists, could not be written, or was cut short by another program.</exception>
    internal static Sighting? WriteNew(string destination, byte[] bytes, Action<string>? beforeFlush = null, KeptProperties? properties = null)
    {
        var written = WriteAndFlush(destination, stream =>
        {
            stream.Write(bytes);
            properties?.GiveTo(destination, stream.SafeFileHandle);
            beforeFlush?.Invoke(destination);
        });

        return written is { } file && file.Length != bytes.Length
            ? throw new IOException("Another program changed the new file before it could take the vault's place.")
            : written;
    }

    private static Sighting? WriteAndFlush(string destination, Action<FileStream> write)
    {
        Sighting? created = null;

        try
        {
            using var stream = Naming(destination, path => new FileStream(path, NewOwnerOnlyFile()));
            created = Sighting.Of(destination);
            write(stream);
            Flush(stream);
        }
        catch
        {
            Discard(destination, created);
            throw;
        }

        return created?.AfterWriting(destination);
    }

    /// <summary>Renames <paramref name="source"/> to <paramref name="destination"/> and flushes the rename to disk.</summary>
    /// <returns>Whether the rename is on disk: false when the system would not flush the destination's folder.</returns>
    /// <exception cref="IOException">The rename was refused; the subclasses and <see cref="UnauthorizedAccessException"/> are <see cref="File.Move(string, string, bool)"/>'s.</exception>
    internal static bool Move(string source, string destination, bool overwrite)
    {
        if (OperatingSystem.IsWindows())
        {
            MoveWritingThrough(source, destination, overwrite);
            return true;
        }

        if (overwrite || !RenamedWithoutReplacing(source, destination))
        {
            File.Move(source, destination, overwrite);
        }

        return SyncDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
    }

    /// <summary>Removes a stale temporary by its name, so a hard link a crash left there to the vault is never written through.</summary>
    /// <remarks>Unlinking a name leaves every other name of the file as it was; any failure leaves it.</remarks>
    internal static void Unlink(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Removes a backup.</summary>
    /// <exception cref="IOException">It could not be removed.</exception>
    internal static void Delete(string path) => File.Delete(path);

    /// <summary>Removes a temporary a crash left at exactly this name, unless another handle holds it; any failure leaves it.</summary>
    /// <remarks>Asks for no identity: where the file system gives none, one left here would refuse every later save.</remarks>
    internal static void DiscardStale(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
        }
    }

    /// <summary>Removes the file identified at creation, if it is still at this name, and leaves another program's.</summary>
    /// <remarks>Where the file system numbers no files the name is all there is: a temporary left there fills the disk that later saves need.</remarks>
    internal static void Discard(string path, Sighting? own)
    {
        if (own is not { } written)
        {
            return;
        }

        if (written.Number == 0)
        {
            DiscardStale(path);
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                PendingFile.Discard(path, written);
                return;
            }

            using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if (written.IsAt(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
        }
    }

    /// <summary>Creates a directory for a vault or its backups, reachable by its owner alone when <paramref name="ownerOnly"/> and the platform says so.</summary>
    /// <exception cref="IOException">It could not be created.</exception>
    internal static void CreateDirectory(string directory, bool ownerOnly)
    {
        Naming(directory, Directory.CreateDirectory);

        if (ownerOnly && !OperatingSystem.IsWindows())
        {
            Restrict(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Makes a backup readable by its owner alone, where the platform says so.</summary>
    internal static void RestrictToOwner(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Restrict(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>The file a save or restore replaces: the final target when <paramref name="path"/> is a symbolic link, so the link stays one.</summary>
    /// <returns><paramref name="path"/> itself when it is not a link or nothing is there yet.</returns>
    /// <exception cref="IOException">The links loop.</exception>
    internal static string WriteTarget(string path)
    {
        try
        {
            return Naming(path, named => File.ResolveLinkTarget(named, returnFinalTarget: true))?.FullName ?? path;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return path;
        }
    }

    /// <summary>A path as a direct Windows call takes it: with <c>\\?\</c>, or <c>\\?\UNC\</c> for a network folder, once it or a longer name beside it passes the 260 characters such a call reads without.</summary>
    /// <param name="full">A full path. .NET's own file calls add the form themselves.</param>
    /// <param name="room">How many characters longer the longest name the call makes from it is.</param>
    /// <returns><paramref name="full"/> itself when it is short or has the form already.</returns>
    internal static string ForWindows(string full, int room = 0) =>
        full.Length + room < _windowsShortPath || full is ['\\', _, '?' or '.', '\\', ..] ? full
        : full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..]
        : @"\\?\" + full;

    /// <summary>Makes or looks up a file or folder at <paramref name="path"/>, and says a name Windows refuses for its length is too long, which it answers as an invalid name or parameter.</summary>
    /// <exception cref="PathTooLongException">The name is longer than Windows takes.</exception>
    internal static T Naming<T>(string path, Func<string, T> make)
    {
        try
        {
            return make(path);
        }
        catch (IOException refused) when (OperatingSystem.IsWindows() && (refused.HResult & 0xFFFF) is _windowsInvalidName or _windowsInvalidParameter && Path.GetFileName(path).Length > _windowsLongestName)
        {
            throw new PathTooLongException(refused.Message, refused);
        }
    }

    /// <summary>Gives a file that is being written the mode of the vault it is to replace.</summary>
    [UnsupportedOSPlatform("windows")]
    internal static void SetMode(SafeFileHandle file, UnixFileMode mode) => File.SetUnixFileMode(file, mode);

    /// <summary>Flushes a directory's entries, so a rename into it survives a power loss; nothing on Windows, whose renames write through.</summary>
    /// <returns>Whether the directory's entries are on disk: true on Windows, false when the directory could not be opened or flushed.</returns>
    /// <remarks>It follows a rename that has already happened, so a false return reports that rename rather than undoing it.</remarks>
    internal static bool SyncDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        var descriptor = Open(System.Text.Encoding.UTF8.GetBytes(directory + '\0'), 0);

        if (descriptor < 0)
        {
            return false;
        }

        var flushed = (OperatingSystem.IsMacOS() && Fcntl(descriptor, _fullFsync) == 0) || Fsync(descriptor) == 0;
        _ = Close(descriptor);
        return flushed;
    }

    /// <summary>Flushes a file's bytes to the drive itself: on macOS by F_FULLFSYNC, since its fsync leaves them in the drive's cache, and by fsync where the file system refuses that.</summary>
    /// <exception cref="IOException">The bytes could not be flushed.</exception>
    internal static void Flush(FileStream stream) => Flush(stream, file => OperatingSystem.IsMacOS() && FullFsync(file));

    /// <summary><see cref="Flush(FileStream)"/> with the F_FULLFSYNC call given, so a test can stand in for a file system that refuses it.</summary>
    internal static void Flush(FileStream stream, Func<SafeFileHandle, bool> fullFsync)
    {
        if (OperatingSystem.IsMacOS())
        {
            stream.Flush(flushToDisk: false);

            if (fullFsync(stream.SafeFileHandle))
            {
                return;
            }
        }

        stream.Flush(flushToDisk: true);
    }

    /// <summary>Asks macOS to write the file's bytes past the drive's cache.</summary>
    /// <returns>Whether it did: false where the file system does not support F_FULLFSYNC.</returns>
    [SupportedOSPlatform("macos")]
    internal static bool FullFsync(SafeFileHandle file)
    {
        var added = false;

        try
        {
            file.DangerousAddRef(ref added);
            return Fcntl((int)file.DangerousGetHandle(), _fullFsync) == 0;
        }
        finally
        {
            if (added)
            {
                file.DangerousRelease();
            }
        }
    }

    private static FileStreamOptions NewOwnerOnlyFile()
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return options;
    }

    [UnsupportedOSPlatform("windows")]
    private static void Restrict(string path, UnixFileMode mode)
    {
        try
        {
            File.SetUnixFileMode(path, mode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file is encrypted either way; a mode this file system will not hold does not make it worthless (T-24).
        }
    }

    /// <summary>Renames in one step that refuses an existing destination, where .NET's no-overwrite move links and then unlinks.</summary>
    /// <returns>False when this system or file system has no such rename, so the caller moves as .NET does.</returns>
    /// <exception cref="IOException">The rename was refused, an existing destination among other reasons.</exception>
    [UnsupportedOSPlatform("windows")]
    private static bool RenamedWithoutReplacing(string source, string destination) => Renamed(source, destination, _renameExclusive, _renameNoReplace);

    /// <summary>Has two files take each other's names in one step, so that nothing saved at either name in between is lost.</summary>
    /// <returns>False when this system or file system has no such rename.</returns>
    /// <exception cref="IOException">The exchange was refused, a missing file among other reasons.</exception>
    [UnsupportedOSPlatform("windows")]
    internal static bool Exchanged(string one, string other) => Renamed(one, other, _renameSwap, _renameExchange);

    [UnsupportedOSPlatform("windows")]
    private static bool Renamed(string source, string destination, uint onMac, uint onLinux)
    {
        var from = System.Text.Encoding.UTF8.GetBytes(source + '\0');
        var to = System.Text.Encoding.UTF8.GetBytes(destination + '\0');
        int result;

        try
        {
            result = OperatingSystem.IsMacOS() ? RenameX(from, to, onMac) : RenameAt2(_atCurrentDirectory, from, _atCurrentDirectory, to, onLinux);
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }

        if (result == 0)
        {
            return true;
        }

        var error = Marshal.GetLastPInvokeError();
        var (notImplemented, notSupported) = OperatingSystem.IsMacOS() ? (78, 45) : (38, 95);

        if (error == _invalidArgument || error == notImplemented || error == notSupported)
        {
            return false;
        }

        var message = Marshal.GetPInvokeErrorMessage(error);

        throw error switch
        {
            2 => new FileNotFoundException(message, source),
            1 or 13 => new UnauthorizedAccessException(message),
            _ => new IOException(message, error),
        };
    }

    [SupportedOSPlatform("windows")]
    private static void MoveWritingThrough(string source, string destination, bool overwrite)
    {
        if (MoveFileEx(ForWindows(Path.GetFullPath(source)), ForWindows(Path.GetFullPath(destination)), _moveWriteThrough | (overwrite ? _moveReplaceExisting : 0)))
        {
            return;
        }

        throw Refused(Marshal.GetLastPInvokeError(), source, destination);
    }

    /// <summary>What a Windows error of making or renaming a file is thrown as.</summary>
    [SupportedOSPlatform("windows")]
    internal static Exception Refused(int error, string source, string destination)
    {
        var message = new Win32Exception(error).Message;

        return error switch
        {
            2 => new FileNotFoundException(message, source),
            3 => new DirectoryNotFoundException(message),
            5 => new UnauthorizedAccessException(message),
            _windowsInvalidName when Path.GetFileName(destination).Length > _windowsLongestName => new PathTooLongException(message),
            206 => new PathTooLongException(message),
            _ => new IOException(message, unchecked((int)0x80070000) | error),
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeList
    {
        public ushort Count;
        public ushort Reserved;
        public uint Common;
        public uint Volume;
        public uint Directory;
        public uint File;
        public uint Fork;
    }

    [DllImport("libc", EntryPoint = "getattrlist", ExactSpelling = true, SetLastError = true)]
    private static extern int GetAttributeList(byte[] nulTerminatedPath, ref AttributeList attributes, [Out] uint[] buffer, nuint size, nuint options);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, [Out] uint[] information);

    [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileEx(string existingFileName, string newFileName, uint flags);

    [DllImport("libc", EntryPoint = "open", ExactSpelling = true, SetLastError = true)]
    private static extern int Open(byte[] nulTerminatedPath, int flags);

    [DllImport("libc", EntryPoint = "pread", ExactSpelling = true, SetLastError = true)]
    private static extern nint ReadAtPosition(SafeFileHandle file, ref byte buffer, nuint count, long position);

    [DllImport("libc", EntryPoint = "fsync", ExactSpelling = true, SetLastError = true)]
    private static extern int Fsync(int descriptor);

    // Declared without fcntl's variadic tail, which F_FULLFSYNC does not take, since arm64 macOS passes variadic arguments differently.
    [DllImport("libc", EntryPoint = "fcntl", ExactSpelling = true, SetLastError = true)]
    private static extern int Fcntl(int descriptor, int command);

    [DllImport("libc", EntryPoint = "renamex_np", ExactSpelling = true, SetLastError = true)]
    private static extern int RenameX(byte[] nulTerminatedFrom, byte[] nulTerminatedTo, uint flags);

    [DllImport("libc", EntryPoint = "renameat2", ExactSpelling = true, SetLastError = true)]
    private static extern int RenameAt2(int fromDirectory, byte[] nulTerminatedFrom, int toDirectory, byte[] nulTerminatedTo, uint flags);

    [DllImport("libc", EntryPoint = "close", ExactSpelling = true, SetLastError = true)]
    private static extern int Close(int descriptor);
}

/// <summary>Raised for a vault's file that is there and cannot be read, which a retry may get past.</summary>
internal sealed class UnreadableVaultFileException(Exception innerException) : IOException(innerException.Message, innerException);
