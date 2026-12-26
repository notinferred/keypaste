using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Whether another open file holds a claim file's exclusive lock, found without taking any lock, so on macOS and Linux a look never makes
/// a claim being taken at that moment fail.
/// </summary>
/// <remarks>
/// <para>
/// .NET claims a file held with no sharing by <c>flock</c> on macOS and Linux. On macOS, <c>lockf</c>'s <c>F_TEST</c> reports a
/// <c>flock</c> lock, since both share one lock list there, and opening the file through libc's <c>open</c> takes none; <c>lockf</c>
/// rather than <c>fcntl</c>, whose variadic argument a P/Invoke can't pass on Apple silicon.
/// </para>
/// <para>
/// On Linux the two are apart, so the look asks for the mark a holder puts beside its lock (<see cref="ClaimHold"/>), which no other
/// lock on the computer can hide. A claim without one, held by an earlier keypaste or not marked yet, is looked for in
/// <c>/proc/locks</c>: a <c>FLOCK</c> write lock on the file's device and inode, in up to four reads. On btrfs that list names
/// another device than <c>stat</c> does, so a lock on the same inode of another device can't be told from this file's.
/// </para>
/// <para>
/// Windows shows a file held with no sharing only by refusing to open it, so the look opens it for an instant, sharing everything. A
/// claim taken in that instant would be refused, so on Windows a caller looks only where a claim is likely held (<see cref="VaultClaim.AppMayHold"/>).
/// </para>
/// <para>
/// <c>DllImport</c> rather than <c>LibraryImport</c> for the reason <c>ChildContainment</c> gives. A look that cannot read the lock
/// says so (<see cref="ClaimState.Unknown"/>), and each caller decides what that means for it.
/// </para>
/// </remarks>
internal static class ClaimLook
{
    private const int _readOnly = 0;

    // Linux's O_CLOEXEC, so a program started during a look inherits no handle of it.
    private const int _closeOnExec = 0x80000;
    private const int _test = 3;

    // A read can miss a held lock but never shows one that is not there, so a free answer takes this many reads that all miss it.
    private const int _lockListReads = 4;

    // The errors macOS's lockf F_TEST gives when another open file holds the lock: EAGAIN and EACCES.
    private const int _wouldBlock = 35;
    private const int _accessDenied = 13;

    // Windows' ERROR_SHARING_VIOLATION, as the runtime gives it.
    private const int _sharingViolation = unchecked((int)0x80070020);

    /// <summary>Whether another open file holds <paramref name="path"/>'s exclusive lock.</summary>
    /// <param name="path">The claim file.</param>
    /// <returns>Free where the file is not there or nothing holds it, held where the look found its holder, and unknown where the look failed.</returns>
    internal static ClaimState Look(string path) => Look(path, ReadLockList);

    /// <summary>Whether another open file holds <paramref name="path"/>'s exclusive lock, Linux's lock list read by <paramref name="readLocks"/>.</summary>
    /// <param name="path">The claim file.</param>
    /// <param name="readLocks">Reads <c>/proc/locks</c>' lines once; used on Linux alone.</param>
    /// <returns>As <see cref="Look(string)"/>.</returns>
    internal static ClaimState Look(string path, Func<IEnumerable<string>> readLocks)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(readLocks);

        if (!File.Exists(path))
        {
            return ClaimState.Free;
        }

        try
        {
            return OperatingSystem.IsMacOS() ? LookOnMac(path)
                : OperatingSystem.IsLinux() ? LookOnLinux(path, readLocks)
                : LookOnWindows(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            return ClaimState.Unknown;
        }
    }

    /// <summary>What <c>lockf</c>'s <c>F_TEST</c> answered, as the claim's state.</summary>
    /// <param name="result">Its return value.</param>
    /// <param name="error">The error it set, read only when <paramref name="result"/> is not 0.</param>
    /// <returns>Free on 0, held on the errors a held lock gives, and unknown on any other.</returns>
    internal static ClaimState FromTest(int result, int error) => result == 0 ? ClaimState.Free
        : error is _wouldBlock or _accessDenied ? ClaimState.Held
        : ClaimState.Unknown;

    /// <summary>Reads <c>/proc/locks</c>' lines once.</summary>
    internal static IEnumerable<string> ReadLockList() => File.ReadAllLines("/proc/locks");

    /// <summary>What up to four reads of the lock list say of a <c>flock</c> write lock on that device and inode, as <see cref="StateIn"/> reads each.</summary>
    /// <param name="readLocks">Reads the list's lines once.</param>
    /// <param name="major">The device's major number.</param>
    /// <param name="minor">The device's minor number.</param>
    /// <param name="inode">The file's inode.</param>
    /// <remarks>
    /// The kernel hands <c>/proc/locks</c> out a page per read and finds its place again by counting entries, so a lock let go of
    /// between two pages hides the entry after it. A read can so miss a held lock but never invents one, so one read that shows it
    /// is held, and only reads that all miss it are free. A lock whose device doesn't match leaves the answer unknown.
    /// </remarks>
    internal static ClaimState StateInReads(Func<IEnumerable<string>> readLocks, ulong major, ulong minor, ulong inode)
    {
        var found = ClaimState.Free;

        for (var read = 0; read < _lockListReads && found != ClaimState.Held; read++)
        {
            var state = StateIn(readLocks(), major, minor, inode);
            found = state == ClaimState.Free ? found : state;
        }

        return found;
    }

    /// <summary>Held while <paramref name="path"/> carries its holder's mark, and otherwise what reads of <c>/proc/locks</c> say of a <c>flock</c> write lock on it.</summary>
    private static ClaimState LookOnLinux(string path, Func<IEnumerable<string>> readLocks)
    {
        // libc's open, since .NET's takes a flock of its own, which a claim taken at that moment would meet.
        using (var file = new SafeFileHandle(open(NativePath(path), _readOnly | _closeOnExec), ownsHandle: true))
        {
            if (!file.IsInvalid && ClaimHold.IsMarked(file))
            {
                return ClaimState.Held;
            }
        }

        var status = new byte[256];

        if (stat(NativePath(path), status) != 0)
        {
            return ClaimState.Unknown;
        }

        var device = BitConverter.ToUInt64(status, 0);
        var inode = BitConverter.ToUInt64(status, 8);
        var major = ((device >> 8) & 0xfff) | ((device >> 32) & ~0xfffUL);
        var minor = (device & 0xff) | ((device >> 12) & ~0xffUL);

        return StateInReads(readLocks, major, minor, inode);
    }

    /// <summary>
    /// Held where a line of <paramref name="locks"/> is a <c>flock</c> write lock held, not waited for, on that device and inode; unknown
    /// where one is on that inode of another device alone; free otherwise.
    /// </summary>
    internal static ClaimState StateIn(IEnumerable<string> locks, ulong major, ulong minor, ulong inode)
    {
        // "1: FLOCK  ADVISORY  WRITE 1234 08:02:56789 0 EOF"; a waiter's line has "->" after the number.
        var found = ClaimState.Free;

        foreach (var line in locks)
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (fields.Length < 6 || fields[1] != "FLOCK" || fields[3] != "WRITE")
            {
                continue;
            }

            var place = fields[5].Split(':');

            if (place.Length == 3
                && ulong.TryParse(place[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var lockMajor)
                && ulong.TryParse(place[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var lockMinor)
                && ulong.TryParse(place[2], NumberStyles.None, CultureInfo.InvariantCulture, out var lockInode)
                && lockInode == inode)
            {
                if ((lockMajor, lockMinor) == (major, minor))
                {
                    return ClaimState.Held;
                }

                found = ClaimState.Unknown;
            }
        }

        return found;
    }

    private static ClaimState LookOnWindows(string path)
    {
        try
        {
            using var free = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ClaimState.Free;
        }
        catch (FileNotFoundException)
        {
            return ClaimState.Free;
        }
        catch (IOException ex) when (ex.HResult == _sharingViolation)
        {
            return ClaimState.Held;
        }
    }

    // libc reads a path as UTF-8 ending in a zero byte.
    private static byte[] NativePath(string path) => System.Text.Encoding.UTF8.GetBytes(path + '\0');

    private static ClaimState LookOnMac(string path)
    {
        var descriptor = open(NativePath(path), _readOnly);

        if (descriptor < 0)
        {
            return ClaimState.Unknown;
        }

        try
        {
            // The whole file, from its start: 0 where no other open file holds it.
            var result = lockf(descriptor, _test, 0);
            return FromTest(result, result == 0 ? 0 : Marshal.GetLastPInvokeError());
        }
        finally
        {
            _ = close(descriptor);
        }
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int open(byte[] path, int flags);

    [DllImport("libc", EntryPoint = "lockf", SetLastError = true)]
    private static extern int lockf(int descriptor, int command, long length);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int close(int descriptor);

    // st_dev and st_ino are the first two 64-bit fields on linux-x64 and linux-arm64 alike.
    [DllImport("libc", EntryPoint = "stat", SetLastError = true)]
    private static extern int stat(byte[] path, byte[] status);
}

/// <summary>What a look at a claim file's lock found.</summary>
internal enum ClaimState
{
    /// <summary>Nothing holds it, or the file is not there.</summary>
    Free,

    /// <summary>Another open file holds it.</summary>
    Held,

    /// <summary>The look could not tell.</summary>
    Unknown,
}
