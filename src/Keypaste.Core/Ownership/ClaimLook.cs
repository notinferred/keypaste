using System.Globalization;
using System.Runtime.InteropServices;

namespace Keypaste.Core.Ownership;

/// <summary>
/// Whether another open file holds a claim file's exclusive lock, found without taking any lock, so a look never makes a claim being
/// taken at that moment fail.
/// </summary>
/// <remarks>
/// <para>
/// .NET claims a file held with no sharing by <c>flock</c> on macOS and Linux. On macOS, <c>lockf</c>'s <c>F_TEST</c> reports a
/// <c>flock</c> lock, since both share one lock list there, and opening the file through libc's <c>open</c> takes none; <c>lockf</c>
/// rather than <c>fcntl</c>, whose variadic argument a P/Invoke can't pass on Apple silicon. On Linux the two are apart, so the look
/// reads <c>/proc/locks</c>, once two reads agree, for a <c>FLOCK</c> write lock on the file's device and inode.
/// </para>
/// <para>
/// <c>DllImport</c> rather than <c>LibraryImport</c> for the reason <c>ChildContainment</c> gives. A look that cannot read the lock
/// says so (<see cref="ClaimState.Unknown"/>), and each caller decides what that means for it.
/// </para>
/// </remarks>
internal static class ClaimLook
{
    private const int _readOnly = 0;
    private const int _test = 3;
    private const int _lockListReads = 8;

    // The errors macOS's lockf F_TEST gives when another open file holds the lock: EAGAIN and EACCES.
    private const int _wouldBlock = 35;
    private const int _accessDenied = 13;

    /// <summary>Whether another open file holds <paramref name="path"/>'s exclusive lock.</summary>
    /// <param name="path">The claim file.</param>
    /// <returns>Free where the file is not there or nothing holds it, held where the look found its holder, and unknown where the look failed.</returns>
    internal static ClaimState Look(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (!File.Exists(path))
        {
            return ClaimState.Free;
        }

        try
        {
            return OperatingSystem.IsMacOS() ? LookOnMac(path)
                : OperatingSystem.IsLinux() ? LookOnLinux(path)
                : ClaimState.Unknown;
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

    /// <summary>The lock list once two reads of it in a row agree, or null where it changed through every read.</summary>
    /// <param name="read">Reads the whole list.</param>
    /// <remarks>
    /// The kernel hands <c>/proc/locks</c> out a page per read and finds its place again by counting entries, so a lock let go of
    /// between two pages hides the entry after it, and a held claim can read as free; a whole list read twice alike had no such gap.
    /// </remarks>
    internal static string? SettledLockList(Func<string> read)
    {
        var last = read();

        for (var again = 1; again < _lockListReads; again++)
        {
            var next = read();

            if (next == last)
            {
                return next;
            }

            last = next;
        }

        return null;
    }

    /// <summary>What <paramref name="locks"/>, <c>/proc/locks</c>'s lines, say of <paramref name="path"/>: held while one is a <c>flock</c> write lock on it.</summary>
    internal static ClaimState LookOnLinux(string path, IEnumerable<string> locks)
    {
        var status = new byte[256];

        if (stat(NativePath(path), status) != 0)
        {
            return ClaimState.Unknown;
        }

        var device = BitConverter.ToUInt64(status, 0);
        var inode = BitConverter.ToUInt64(status, 8);
        var major = ((device >> 8) & 0xfff) | ((device >> 32) & ~0xfffUL);
        var minor = (device & 0xff) | ((device >> 12) & ~0xffUL);

        return Holds(locks, major, minor, inode) ? ClaimState.Held : ClaimState.Free;
    }

    /// <summary>Whether a line of <paramref name="locks"/> is a <c>flock</c> write lock held, not waited for, on that device and inode.</summary>
    internal static bool Holds(IEnumerable<string> locks, ulong major, ulong minor, ulong inode)
    {
        // "1: FLOCK  ADVISORY  WRITE 1234 08:02:56789 0 EOF"; a waiter's line has "->" after the number.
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
                && (lockMajor, lockMinor, lockInode) == (major, minor, inode))
            {
                return true;
            }
        }

        return false;
    }

    // libc reads a path as UTF-8 ending in a zero byte.
    private static byte[] NativePath(string path) => System.Text.Encoding.UTF8.GetBytes(path + '\0');

    private static ClaimState LookOnLinux(string path) =>
        SettledLockList(() => File.ReadAllText("/proc/locks")) is { } locks ? LookOnLinux(path, locks.Split('\n')) : ClaimState.Unknown;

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
