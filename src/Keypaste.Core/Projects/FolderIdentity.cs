using System.Runtime.InteropServices;

namespace Keypaste.Core.Projects;

/// <summary>Which folder stands at a path: the same while things in it come and go, and another once a different folder takes its place.</summary>
/// <remarks>
/// On macOS and Windows a folder's creation time tells it apart. On Linux .NET answers that with the folder's last change, which every
/// file added to it moves, so Linux is asked for the folder's number and birth time itself. A file system can give a deleted folder's
/// number to the next one, and only the birth time tells those two apart: where it keeps none, they look the same.
/// </remarks>
/// <param name="Device">The file system the folder is on, on Linux; 0 elsewhere.</param>
/// <param name="Number">The folder's number on that file system, on Linux; 0 elsewhere.</param>
/// <param name="Born">When the folder was made, or null where the file system does not keep it.</param>
public sealed record FolderIdentity(ulong Device, ulong Number, DateTime? Born)
{
    private const int _statusBytes = 256;
    private const int _fromWorkingFolder = -100;
    private const int _describeLinks = 0x100;
    private const uint _number = 0x100;
    private const uint _birth = 0x800;

    /// <summary>Reads which folder is at a path.</summary>
    /// <param name="folder">The folder, its links resolved.</param>
    /// <returns>Its identity, or null when no folder is there or the system could not say.</returns>
    /// <exception cref="IOException">The folder could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The folder may not be read.</exception>
    public static FolderIdentity? Of(string folder)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);

        if (!Directory.Exists(folder))
        {
            return null;
        }

        return OperatingSystem.IsLinux() ? OnLinux(folder) : new FolderIdentity(0, 0, Directory.GetCreationTimeUtc(folder));
    }

    /// <summary>Which folder or file is at a path on Linux, a link there not followed, or null when the system could not say.</summary>
    internal static FolderIdentity? OnLinux(string folder)
    {
        var status = new byte[_statusBytes];

        try
        {
            if (statx(_fromWorkingFolder, Encoding.UTF8.GetBytes(folder + '\0'), _describeLinks, _number | _birth, status) != 0)
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }

        // struct statx is laid out alike on every processor: what was answered at 0, the number at 32, the birth time at 80 and the device at 136.
        var answered = Word(0);

        if ((answered & _number) == 0)
        {
            return null;
        }

        DateTime? born = (answered & _birth) == 0 ? null
            : DateTime.UnixEpoch.AddTicks((Long(80) * TimeSpan.TicksPerSecond) + (Word(88) / TimeSpan.NanosecondsPerTick));

        return new FolderIdentity(((ulong)Word(136) << 32) | Word(140), (ulong)Long(32), born);

        uint Word(int at) => BitConverter.ToUInt32(status, at);

        long Long(int at) => BitConverter.ToInt64(status, at);
    }

    // glibc exports it, as musl does only from 1.2.5, and unlike stat its fields do not move between processors.
    [DllImport("libc", EntryPoint = "statx", ExactSpelling = true)]
    private static extern int statx(int from, byte[] path, int flags, uint wanted, byte[] status);
}
