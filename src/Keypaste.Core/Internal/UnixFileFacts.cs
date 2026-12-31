using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Keypaste.Core.Internal;

/// <summary>On macOS and Linux: a file opened for reading only when it is a regular file.</summary>
/// <remarks>
/// .NET reports a FIFO or a device as an ordinary file of length zero, and opening a FIFO waits for a writer. So a file keypaste reads
/// by itself is opened here without waiting, refused unless it can seek, as only a regular file here can, and read through that same
/// descriptor: nothing can be swapped in between the check and the read.
/// </remarks>
[UnsupportedOSPlatform("windows")]
internal static class UnixFileFacts
{
    /// <summary>Why an opened pipe or device is refused even when it is readable.</summary>
    internal const string NotRegular = "is not a regular file, so keypaste does not read it";

    private const int _readOnly = 0;
    private const int _noSuchFile = 2;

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
                problem = NotRegular;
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
}
