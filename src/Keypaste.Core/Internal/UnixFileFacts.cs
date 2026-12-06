using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Internal;

/// <summary>Who owns a name in a folder, as far as the system said.</summary>
internal enum FileOwner
{
    /// <summary>The user this process runs as.</summary>
    ThisUser = 0,

    /// <summary>Another user.</summary>
    AnotherUser = 1,

    /// <summary>The system could not be asked, or did not answer.</summary>
    Unknown = 2,
}

/// <summary>On macOS and Linux: who owns a name, and a file opened for reading only when it is a regular file.</summary>
/// <remarks>
/// <para>
/// .NET reports a FIFO or a device as an ordinary file of length zero, and opening a FIFO waits for a writer. So a file keypaste reads
/// by itself is opened here without waiting, refused unless it can seek, as only a regular file here can, and read through that same
/// descriptor: nothing can be swapped in between the check and the read.
/// </para>
/// <para>
/// .NET has no public call for a file's owner, and <c>struct stat</c> differs between macOS and Linux and between Linux's x64 and arm64.
/// The owner is read through the runtime's own native shim, the call <see cref="FileInfo"/> makes, whose first fields hold the same
/// place in every .NET since 3.0. That shim is not a public interface, so any failure to call it answers <see cref="FileOwner.Unknown"/>,
/// which the caller refuses.
/// </para>
/// </remarks>
[UnsupportedOSPlatform("windows")]
internal static class UnixFileFacts
{
    private const int _readOnly = 0;
    private const int _noSuchFile = 2;

    /// <summary>The user this process runs as.</summary>
    internal static uint CurrentUser => GetEUid();

    /// <summary>Who owns the name itself, a link described rather than followed.</summary>
    /// <param name="path">The name.</param>
    /// <returns>Its owner, or <see cref="FileOwner.Unknown"/> when nothing is there or the system could not be asked.</returns>
    internal static FileOwner OwnerOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);

        try
        {
            if (LStat(Encoding.UTF8.GetBytes(path + '\0'), out var status) != 0)
            {
                return FileOwner.Unknown;
            }

            return status.Uid == CurrentUser ? FileOwner.ThisUser : FileOwner.AnotherUser;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or MarshalDirectiveException)
        {
            return FileOwner.Unknown;
        }
    }

    /// <summary>
    /// Opens a file for reading without following a link at its last step and without waiting for a writer, and keeps it open only
    /// when it is a regular file.
    /// </summary>
    /// <param name="path">The file, a link already resolved.</param>
    /// <param name="stream">The open file, which the caller reads and disposes, or null.</param>
    /// <param name="missing">Whether nothing was there.</param>
    /// <param name="problem">Why it was not opened, worded to follow the file's name, otherwise empty.</param>
    /// <returns>Whether it was opened.</returns>
    internal static bool TryOpenRegular(string path, [NotNullWhen(true)] out FileStream? stream, out bool missing, out string problem)
    {
        ArgumentNullException.ThrowIfNull(path);

        stream = null;
        missing = false;
        int descriptor;

        try
        {
            descriptor = Open(Encoding.UTF8.GetBytes(path + '\0'), _readOnly | Flags.NonBlocking | Flags.CloseOnExec | Flags.NoFollow);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or MarshalDirectiveException)
        {
            problem = $"could not be opened: {ex.Message}";
            return false;
        }

        if (descriptor < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            missing = error == _noSuchFile;
            problem = error == Flags.TooManyLinks
                ? "became a link after keypaste looked, which keypaste does not follow"
                : $"could not be opened: {Marshal.GetPInvokeErrorMessage(error)}";
            return false;
        }

        SafeFileHandle? handle = new(descriptor, ownsHandle: true);
        FileStream? opened = null;

        try
        {
            opened = new FileStream(handle, FileAccess.Read, bufferSize: 0);
            handle = null;

            if (!opened.CanSeek)
            {
                problem = "is not a regular file, so keypaste does not read it";
                return false;
            }

            (stream, opened) = (opened, null);
            problem = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            problem = $"could not be read: {ex.Message}";
            return false;
        }
        finally
        {
            opened?.Dispose();
            handle?.Dispose();
        }
    }

    [DllImport("libSystem.Native", EntryPoint = "SystemNative_LStat", ExactSpelling = true, SetLastError = true)]
    private static extern int LStat(byte[] nulTerminatedPath, out FileStatus output);

    [DllImport("libc", EntryPoint = "geteuid", ExactSpelling = true)]
    private static extern uint GetEUid();

    // Declared without open's variadic mode, which a read never takes, since arm64 macOS passes variadic arguments differently.
    [DllImport("libc", EntryPoint = "open", ExactSpelling = true, SetLastError = true)]
    private static extern int Open(byte[] nulTerminatedPath, int flags);

    /// <summary>The open flags and the error a link at the last step gives, whose values differ between macOS and Linux, and for <c>O_NOFOLLOW</c> between Linux's x64 and arm64.</summary>
    private static class Flags
    {
        internal static int TooManyLinks { get; } = OperatingSystem.IsMacOS() ? 62 : 40;

        internal static int NonBlocking { get; } = OperatingSystem.IsMacOS() ? 0x4 : 0x800;

        internal static int CloseOnExec { get; } = OperatingSystem.IsMacOS() ? 0x1000000 : 0x80000;

        internal static int NoFollow { get; } = OperatingSystem.IsMacOS() ? 0x100
            : RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.Arm ? 0x8000
            : 0x20000;
    }

    // The runtime's FileStatus: Flags, Mode, Uid and Gid first, then times and sizes, padded past any field a later runtime adds.
    [StructLayout(LayoutKind.Sequential)]
    private struct FileStatus
    {
        internal int Flags;
        internal int Mode;
        internal uint Uid;
        internal uint Gid;

        internal Padding Rest;
    }

    [System.Runtime.CompilerServices.InlineArray(32)]
    private struct Padding
    {
        private long _element;
    }
}
