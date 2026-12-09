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
/// reads <c>/proc/locks</c> for a <c>FLOCK</c> write lock on the file's device and inode.
/// </para>
/// <para>
/// <c>DllImport</c> rather than <c>LibraryImport</c> for the reason <c>ChildContainment</c> gives. Anything the look cannot read
/// answers held, so a request then starts no app, as before S-0008c.
/// </para>
/// </remarks>
internal static class ClaimLook
{
    private const int _readOnly = 0;
    private const int _test = 3;

    /// <summary>Whether another open file holds <paramref name="path"/>'s exclusive lock.</summary>
    /// <param name="path">The claim file.</param>
    /// <returns>False where the file is not there or nothing holds it; true where it is held or the look failed.</returns>
    internal static bool IsHeld(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);

        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            return OperatingSystem.IsMacOS() ? HeldOnMac(path) : !OperatingSystem.IsLinux() || HeldOnLinux(path, File.ReadAllLines("/proc/locks"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }
    }

    /// <summary>Whether <paramref name="locks"/>, <c>/proc/locks</c>'s lines, holds a <c>flock</c> write lock on <paramref name="path"/>.</summary>
    internal static bool HeldOnLinux(string path, IEnumerable<string> locks)
    {
        var status = new byte[256];

        if (stat(NativePath(path), status) != 0)
        {
            return true;
        }

        var device = BitConverter.ToUInt64(status, 0);
        var inode = BitConverter.ToUInt64(status, 8);
        var major = ((device >> 8) & 0xfff) | ((device >> 32) & ~0xfffUL);
        var minor = (device & 0xff) | ((device >> 12) & ~0xffUL);

        return Holds(locks, major, minor, inode);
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

    private static bool HeldOnMac(string path)
    {
        var descriptor = open(NativePath(path), _readOnly);

        if (descriptor < 0)
        {
            return true;
        }

        try
        {
            // The whole file, from its start: 0 where no other open file holds it.
            return lockf(descriptor, _test, 0) != 0;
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
