using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Core.Internal;

/// <summary>Reads what marks a vault's file, its folder or its disk read-only, without writing anything.</summary>
internal static class ReadOnlyMarks
{
    private const UnixFileMode _anyWrite = UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite;
    private const int _writeAccess = 2;
    private const int _readOnlyFileSystem = 30;
    private const int _atCurrentDirectory = -100;
    private const uint _immutableLinux = 0x10;
    private const uint _immutableMac = 0x2 | 0x20000;
    private const uint _readOnlyVolume = 0x80000;

    /// <summary>What marks the file <paramref name="path"/> names, or a link there points to, or null; a file that cannot be asked is not marked.</summary>
    internal static VaultWriteBlock? Of(string path)
    {
        try
        {
            var target = Path.GetFullPath(VaultFiles.WriteTarget(path));
            var folder = Path.GetDirectoryName(target);
            var exists = File.Exists(target);

            if (OperatingSystem.IsWindows())
            {
                return !exists ? null
                    : File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly) ? VaultWriteBlock.File
                    : IsOnReadOnlyVolume(target) ? VaultWriteBlock.Disk
                    : null;
            }

            // The mode is read rather than asked of the system, which lets root write a file nobody may.
            return exists && (File.GetUnixFileMode(target) & _anyWrite) == 0 ? VaultWriteBlock.File
                : exists && IsImmutable(target) ? VaultWriteBlock.Locked
                : folder is null || !Directory.Exists(folder) ? null
                : IsOnReadOnlyDisk(exists ? target : folder) ? VaultWriteBlock.Disk
                : IsImmutable(folder) || IsClosedToAll(folder) ? VaultWriteBlock.Folder
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Whether a folder nobody may write is closed to this account too, which root, or an access list, may still write.</summary>
    [UnsupportedOSPlatform("windows")]
    private static bool IsClosedToAll(string folder) =>
        (File.GetUnixFileMode(folder) & _anyWrite) == 0 && Access(Terminated(folder), _writeAccess) != 0;

    /// <summary>Whether the system answers that the file system itself is read-only, the one refusal of a write that says nothing of who asks.</summary>
    [UnsupportedOSPlatform("windows")]
    private static bool IsOnReadOnlyDisk(string path) =>
        Access(Terminated(path), _writeAccess) != 0 && Marshal.GetLastPInvokeError() == _readOnlyFileSystem;

    [UnsupportedOSPlatform("windows")]
    private static bool IsImmutable(string path) => OperatingSystem.IsMacOS() ? IsLockedOnMac(path) : OperatingSystem.IsLinux() && IsImmutableOnLinux(path);

    private static bool IsLockedOnMac(string path)
    {
        // Asks for ATTR_CMN_FLAGS alone, whose answer is its length and then the file's flags.
        var asked = new AttributeList { Count = 5, Common = 0x00040000 };
        var answer = new uint[2];
        return GetAttributeList(Terminated(path), ref asked, answer, sizeof(uint) * 2, 0) == 0 && (answer[1] & _immutableMac) != 0;
    }

    private static bool IsImmutableOnLinux(string path)
    {
        // struct statx, 256 bytes, holds the attributes as its second eight.
        var answer = new ulong[32];

        try
        {
            return Statx(_atCurrentDirectory, Terminated(path), 0, 0, answer) == 0 && (answer[1] & _immutableLinux) != 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsOnReadOnlyVolume(string path)
    {
        using var file = VaultFiles.OpenRead(path);
        return GetVolumeInformationByHandle(file.SafeFileHandle, 0, 0, 0, 0, out var flags, 0, 0) && (flags & _readOnlyVolume) != 0;
    }

    private static byte[] Terminated(string path) => Encoding.UTF8.GetBytes(path + '\0');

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

    [DllImport("libc", EntryPoint = "access", ExactSpelling = true, SetLastError = true)]
    private static extern int Access(byte[] nulTerminatedPath, int mode);

    [DllImport("libc", EntryPoint = "getattrlist", ExactSpelling = true, SetLastError = true)]
    private static extern int GetAttributeList(byte[] nulTerminatedPath, ref AttributeList attributes, [Out] uint[] buffer, nuint size, nuint options);

    [DllImport("libc", EntryPoint = "statx", ExactSpelling = true, SetLastError = true)]
    private static extern int Statx(int directory, byte[] nulTerminatedPath, int flags, uint mask, [Out] ulong[] buffer);

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationByHandleW", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformationByHandle(
        Microsoft.Win32.SafeHandles.SafeFileHandle file, nint volumeName, uint volumeNameSize, nint serial, nint longestName, out uint flags, nint fileSystemName, uint fileSystemNameSize);
}
