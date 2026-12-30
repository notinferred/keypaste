using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Keypaste.Local;

/// <summary>A running process as the operating system describes it.</summary>
/// <param name="Pid">Its id.</param>
/// <param name="Path">Its executable, or null when the system did not say.</param>
/// <param name="Parent">The id of the process that started it, or null.</param>
/// <param name="Started">When it started, in the system's own units, which only compare with another process's; null when unknown.</param>
/// <param name="Terminal">Its controlling terminal's device number on Linux and macOS, or null when it has none, on Windows, or when the system did not say.</param>
public sealed record ProcessFacts(int Pid, string? Path, int? Parent, long? Started, long? Terminal = null);

/// <summary>Reads processes by id, so a pipe's caller can be traced to the app that started it.</summary>
public interface IProcessTree
{
    /// <summary>The process with <paramref name="pid"/>, or null when it is gone or cannot be read.</summary>
    ProcessFacts? Read(int pid);
}

/// <summary>
/// The operating system's processes: <c>/proc</c> on Linux, <c>proc_pidinfo</c> on macOS, and on Windows
/// <c>NtQueryInformationProcess</c> with the process's creation time.
/// </summary>
/// <remarks>
/// A parent's id can be reused once it exits, so a start time is read with each process and a caller compares them.
/// <c>DllImport</c> rather than <c>LibraryImport</c> for the reason <c>NativeSignals</c> gives.
/// </remarks>
public sealed class SystemProcessTree : IProcessTree
{
    /// <summary>The one reader.</summary>
    public static SystemProcessTree Instance { get; } = new();

    private const int _procPidTbsdInfo = 3;
    private const int _macPathBytes = 4096;
    private const uint _queryLimitedInformation = 0x1000;
    private const uint _stillActive = 259;

    /// <inheritdoc/>
    public ProcessFacts? Read(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }

        try
        {
            return OperatingSystem.IsLinux() ? LinuxOf(pid)
                : OperatingSystem.IsMacOS() ? MacOf(pid)
                : OperatingSystem.IsWindows() ? WindowsOf(pid)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or EntryPointNotFoundException or DllNotFoundException)
        {
            return null;
        }
    }

    private static ProcessFacts? LinuxOf(int pid)
    {
        var stat = File.ReadAllText(string.Create(CultureInfo.InvariantCulture, $"/proc/{pid}/stat"));

        // The command name is in parentheses and may hold spaces or parentheses itself, so fields are counted after the last ')'.
        var fields = stat[(stat.LastIndexOf(')', StringComparison.Ordinal) + 2)..].Split(' ');

        // An ended process stays listed until its parent collects it.
        if (fields[0] is "Z" or "X")
        {
            return null;
        }

        var parent = int.Parse(fields[1], CultureInfo.InvariantCulture);
        var started = long.Parse(fields[19], CultureInfo.InvariantCulture);
        var terminal = long.Parse(fields[4], CultureInfo.InvariantCulture);
        var path = new FileInfo(string.Create(CultureInfo.InvariantCulture, $"/proc/{pid}/exe")).LinkTarget;

        // tty_nr is 0 for a process with no controlling terminal.
        return new ProcessFacts(pid, path, parent, started, terminal == 0 ? null : terminal);
    }

    [SupportedOSPlatform("macos")]
    private static ProcessFacts? MacOf(int pid)
    {
        var size = Marshal.SizeOf<MacBsdInfo>();

        if (proc_pidinfo(pid, _procPidTbsdInfo, 0, out var info, size) != size)
        {
            return null;
        }

        var buffer = new byte[_macPathBytes];
        var length = proc_pidpath(pid, buffer, (uint)buffer.Length);
        var path = length > 0 ? System.Text.Encoding.UTF8.GetString(buffer, 0, length) : null;
        var started = (checked((long)info.StartSeconds) * 1_000_000) + (long)info.StartMicroseconds;

        // e_tdev is NODEV, all bits set, for a process with no controlling terminal.
        long? terminal = info.Terminal == uint.MaxValue ? null : info.Terminal;

        return new ProcessFacts(pid, path, (int)info.Parent, started, terminal);
    }

    [SupportedOSPlatform("windows")]
    private static ProcessFacts? WindowsOf(int pid)
    {
        var process = OpenProcess(_queryLimitedInformation, inheritHandle: false, (uint)pid);

        if (process == 0)
        {
            return null;
        }

        try
        {
            // An ended process can still be opened while another program holds a handle to it.
            if (GetExitCodeProcess(process, out var exitCode) && exitCode != _stillActive)
            {
                return null;
            }

            int? parent = NtQueryInformationProcess(process, 0, out var basic, Marshal.SizeOf<WindowsBasicInformation>(), out _) == 0
                ? (int)basic.InheritedFromUniqueProcessId
                : null;
            long? started = GetProcessTimes(process, out var created, out _, out _, out _) ? created : null;
            var buffer = new char[32768];
            var length = buffer.Length;
            var path = QueryFullProcessImageNameW(process, 0, buffer, ref length) ? new string(buffer, 0, length) : null;

            return new ProcessFacts(pid, path, parent, started);
        }
        finally
        {
            _ = CloseHandle(process);
        }
    }

    /// <summary>macOS's 136-byte <c>struct proc_bsdinfo</c>, of which the parent, the controlling terminal and the start time are read.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 136)]
    private struct MacBsdInfo
    {
        [FieldOffset(16)]
        public uint Parent;

        [FieldOffset(108)]
        public uint Terminal;

        [FieldOffset(120)]
        public ulong StartSeconds;

        [FieldOffset(128)]
        public ulong StartMicroseconds;
    }

    /// <summary>Windows's <c>PROCESS_BASIC_INFORMATION</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsBasicInformation
    {
        public nint ExitStatus;
        public nint PebBaseAddress;
        public nint AffinityMask;
        public nint BasePriority;
        public nint UniqueProcessId;
        public nint InheritedFromUniqueProcessId;
    }

    [DllImport("libc", EntryPoint = "proc_pidinfo", SetLastError = true)]
    private static extern int proc_pidinfo(int pid, int flavor, ulong argument, out MacBsdInfo info, int size);

    [DllImport("libc", EntryPoint = "proc_pidpath", SetLastError = true)]
    private static extern int proc_pidpath(int pid, [Out] byte[] buffer, uint size);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationProcess(nint process, int informationClass, out WindowsBasicInformation information, int length, out int returned);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(nint process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(nint process, out uint exitCode);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint process, uint flags, [Out] char[] name, ref int size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
