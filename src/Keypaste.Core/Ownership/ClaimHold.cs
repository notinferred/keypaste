using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Ownership;

/// <summary>
/// A claim file held so no other process can hold it, on Linux with a mark beside the hold that a look can ask the system about.
/// </summary>
/// <remarks>
/// <para>
/// The hold is .NET's exclusive file, on Linux a <c>flock</c>, and it alone decides who has the claim. Linux tells of another process's
/// <c>flock</c> only in <c>/proc/locks</c>, a list whose reads can miss an entry. The mark is a lock of the other kind, <c>fcntl</c>'s
/// on the same open file, which never meets the <c>flock</c> and which <c>F_OFD_GETLK</c> tests without taking it.
/// </para>
/// <para>
/// The mark is the open file's rather than the process's, so closing another handle on the file, as a look does, leaves it. The
/// system lets go of both when the holder dies. <c>DllImport</c> for the reason <c>ChildContainment</c> gives, and <c>fcntl</c> is
/// declared with its one argument, as <c>MemoryFile</c> says.
/// </para>
/// </remarks>
internal sealed class ClaimHold : IDisposable
{
    // fcntl's commands and lock types on Linux, the same on x64 and arm64.
    private const int _testMark = 36;
    private const int _setMark = 37;
    private const short _exclusive = 1;
    private const short _unlocked = 2;

    // What .NET's error carries when another handle holds the file: Windows' sharing and lock violations, EAGAIN elsewhere.
    private const int _sharingViolation = 32;
    private const int _lockViolation = 33;
    private const int _againLinux = 11;
    private const int _againMac = 35;

    private readonly FileStream _held;

    private ClaimHold(FileStream held) => _held = held;

    /// <summary>Whether taking a lock failed because another handle holds it, rather than for any other reason, such as a full disk.</summary>
    internal static bool IsHeldElsewhere(IOException refused) =>
        OperatingSystem.IsWindows()
            ? (refused.HResult & 0xFFFF) is _sharingViolation or _lockViolation
            : refused.HResult == (OperatingSystem.IsMacOS() ? _againMac : _againLinux);

    /// <summary>Holds a claim file, created owner-only if it is new.</summary>
    /// <param name="path">The claim file.</param>
    /// <returns>The hold.</returns>
    /// <exception cref="IOException">Another process holds it, or it can't be opened.</exception>
    /// <exception cref="UnauthorizedAccessException">This user may not write it.</exception>
    internal static ClaimHold Take(string path)
    {
        var held = HomeFiles.Hold(path);

        // A file system that refuses the mark leaves the claim held all the same, and a look then reads the lock list.
        Mark(held.SafeFileHandle, _exclusive);
        return new ClaimHold(held);
    }

    /// <summary>Whether another open file carries the mark on the file <paramref name="handle"/> opened.</summary>
    /// <param name="handle">The claim file, opened to read.</param>
    /// <returns>True while it is marked; false where it isn't or the system can't say.</returns>
    internal static bool IsMarked(SafeFileHandle handle)
    {
        var mark = new FileLock { Type = _exclusive };
        return OperatingSystem.IsLinux() && Fcntl(handle, _testMark, ref mark) == 0 && mark.Type != _unlocked;
    }

    /// <summary>Lets the claim go.</summary>
    public void Dispose()
    {
        // Taken off by name, since a program being started holds a copy of every handle for a moment and would keep the mark.
        if (!_held.SafeFileHandle.IsClosed)
        {
            Mark(_held.SafeFileHandle, _unlocked);
        }

        _held.Dispose();
    }

    private static void Mark(SafeFileHandle handle, short type)
    {
        if (OperatingSystem.IsLinux())
        {
            var mark = new FileLock { Type = type };
            _ = Fcntl(handle, _setMark, ref mark);
        }
    }

    [DllImport("libc", EntryPoint = "fcntl", ExactSpelling = true, SetLastError = true)]
    private static extern int Fcntl(SafeFileHandle descriptor, int command, ref FileLock range);

    // Linux's struct flock on 64-bit systems; a start and length of 0 are the whole file.
    [StructLayout(LayoutKind.Sequential)]
    private struct FileLock
    {
        internal short Type;
        internal short Whence;
        internal long Start;
        internal long Length;
        internal int Process;
    }
}
